using Weavie.Core.Connectors;
using Weavie.Core.Inference;

namespace Weavie.Core.Usage;

/// <summary>An exact decimal amount suitable for display without binary floating-point rounding.</summary>
public sealed record UsagePrice(string Amount, string Currency) {
	internal static UsagePrice From(ConnectorCost cost) => new(cost.Amount.ToString(System.Globalization.CultureInfo.InvariantCulture), cost.Currency);
}

/// <summary>One attributable contribution or an individually identified coverage gap.</summary>
public sealed record UsageContribution(string Activity, string Provider, string? Model, int Count, UsageFigures Figures, ModelReport? LastReading, IReadOnlyList<UsagePrice> ReportedCosts);

/// <summary>Token and monetary coverage are independent. Raw observations of uncertain scope are separate.</summary>
public sealed record UsageFigures(InferenceUsage Tokens, string Coverage, UsagePrice? Cost, long? Requests, IReadOnlyList<string> Gaps, IReadOnlyList<string> PartialComponents);

/// <summary>A named run, visit or session subtotal with ranked contributing activities.</summary>
public sealed record UsageSummary(string? Run, int Visit, UsageFigures Figures, IReadOnlyList<UsageContribution> Contributors);

/// <summary>One turn in the selected visit, in dispatch order.</summary>
public sealed record UsageTurn(int Number, string Provider, string? Model, UsageFigures Figures, InferenceUsage? UnscopedReading);

/// <summary>A ranked workflow or non-workflow subtotal for the session indicator.</summary>
public sealed record UsageSubtotal(string Label, UsageFigures Figures);

/// <summary>The local evidence for one open usage preview.</summary>
public sealed record UsageInspection(UsageSummary? Summary, VisitTiming? Timing, IReadOnlyList<UsageSubtotal> Subtotals, IReadOnlyList<UsageTurn> Turns);

/// <summary>A revision of the session account with its run and visit subtotals.</summary>
public sealed record UsageProjection(long Revision, UsageSummary Session, IReadOnlyList<UsageSummary> Scopes) {
	/// <summary>The observed activity within each visit.</summary>
	public VisitTiming[] Timings { get; init; } = [];

	internal static UsageProjection Build(long revision, ModelAttempt[] attempts, IReadOnlyList<string> gaps, Func<UsageOwner, IReadOnlyList<string>> scopeGaps, IReadOnlyDictionary<(string, int), int> parents) {
		attempts = [.. attempts, .. ConversationBounds(attempts)];
		var groups = attempts.SelectMany(attempt => ScopesOf(attempt.Owner, parents).Select(scope => (scope, attempt)))
			.GroupBy(pair => pair.scope, pair => pair.attempt);
		return new(revision, Summary(null, 0, attempts, gaps),
			[.. groups.Select(group => Summary(group.Key.Run, group.Key.Visit, [.. group], scopeGaps(group.Key)))
				.OrderByDescending(scope => scope.Figures.Tokens.TotalTokens)]);
	}

	// On a fresh ACP conversation both interpretations cover at least the largest reading seen.
	// The first prompt was already charged. Only the increase is safe, and its visit may be unknowable.
	private static IEnumerable<ModelAttempt> ConversationBounds(ModelAttempt[] attempts) {
		foreach (var stream in attempts.Where(a => a.Source.Conversation.Length > 0).GroupBy(a => a.Source.Conversation)) {
			var first = stream.FirstOrDefault(a => a.Source.Attributable);
			if (first is null) continue;
			long maximum = stream.Where(a => a.State == "settled" && a.Report?.Provisional != true).Max(a => a.Report?.Tokens?.TotalTokens) ?? 0;
			long increase = maximum - (first.State == "settled" && first.Report?.Provisional == false ? first.Report.Tokens?.TotalTokens ?? 0 : 0);
			if (increase <= 0) continue;
			UsageOwner[] owners = [.. stream.Select(a => a.Owner).Distinct()];
			var owner = owners.Length == 1 ? owners[0] : owners.All(o => o.Run == owners[0].Run) && owners[0].Run is not null
				? new(owners[0].Run, 0) : new(null, -1);
			yield return new(first.Id, owner, "Conversation lower bound", first.Source with { Model = null }, "bound",
				new(new() { TotalTokens = increase }, null, null, null));
		}
	}

	private static IEnumerable<UsageOwner> ScopesOf(UsageOwner owner, IReadOnlyDictionary<(string, int), int> parents) {
		if (owner.Run is { } run) {
			for (int id = owner.Visit; id > 0; id = parents.GetValueOrDefault((run, id))) yield return new(run, id);
		}
		yield return new(owner.Run, owner.Visit == -1 ? -1 : 0);
	}

	private static UsageSummary Summary(string? run, int visit, ModelAttempt[] attempts, IReadOnlyList<string> gaps) => new(run, visit,
		Figures(attempts, gaps), [.. attempts.GroupBy(attempt => (attempt.Activity, attempt.Source.Provider, Model: attempt.Report?.Model ?? attempt.Source.Model))
			.Select(group => new UsageContribution(group.Key.Activity, group.Key.Provider, group.Key.Model, group.Count(), Figures([.. group], []),
				group.LastOrDefault(a => a.Report?.Tokens is not null && (!a.Source.Attributable || a.Report.Provisional || a.State is "pending" or "unresolved"))?.Report,
				[.. group.Where(a => a.State == "settled" && a.Report?.Provisional == false).Select(a => a.Report?.Cost).OfType<ConnectorCost>().Select(UsagePrice.From)]))
			.OrderByDescending(row => row.Figures.Tokens.TotalTokens)]);

	internal static UsageFigures Figures(ModelAttempt[] attempts, IReadOnlyList<string> inheritedGaps) {
		var gaps = inheritedGaps.ToHashSet(StringComparer.Ordinal);
		var tokens = new List<InferenceUsage>();
		foreach (var attempt in attempts) {
			if (attempt.State == "opaque") gaps.Add("Tool execution may include unreported model work");
			else if (attempt.State == "conflict") gaps.Add(attempt.Activity + " has conflicting final reports");
			else if (attempt.State == "bound") gaps.Add("Conversation readings have uncertain scope");
			else if (attempt.State == "pending") gaps.Add(attempt.Activity + " pending");
			else if (attempt.Report?.Provisional == true) gaps.Add(attempt.Activity + " has a provisional reading");
			else if (attempt.State == "unresolved") gaps.Add(attempt.Activity + " interrupted");
			else if (attempt.Report?.Tokens?.TotalTokens is null) gaps.Add(attempt.Activity + " has no reported total");
			if (!attempt.Source.Attributable && attempt.Report?.Tokens is not null) {
				gaps.Add(attempt.Activity + " reported tokens of uncertain scope");
			} else if (attempt.State is "settled" or "bound" && attempt.Report is { Tokens: { } reported, Provisional: false }) tokens.Add(reported);
		}
		var partial = new List<string>();
		long? Component(string name, Func<InferenceUsage, long?> read) {
			long[] known = [.. tokens.Select(read).OfType<long>()];
			if (known.Length == 0) return null;
			if (known.Length != attempts.Length || inheritedGaps.Count > 0 || gaps.Count > 0) partial.Add(name);
			return Sum(known);
		}
		long[] totals = [.. tokens.Select(t => t.TotalTokens).OfType<long>()];
		var value = new InferenceUsage {
			TotalTokens = Sum(totals),
			InputTokens = Component("inputTokens", t => t.InputTokens),
			OutputTokens = Component("outputTokens", t => t.OutputTokens),
			CachedInputTokens = Component("cachedInputTokens", t => t.CachedInputTokens),
			CachedWriteTokens = Component("cachedWriteTokens", t => t.CachedWriteTokens),
			ThoughtTokens = Component("thoughtTokens", t => t.ThoughtTokens),
			FreshInputTokens = Component("freshInputTokens", t => t.FreshInputTokens),
		};
		ModelAttempt[] pricedAttempts = [.. attempts.Where(a => a.State != "bound")];
		var costs = pricedAttempts.Where(a => a.State == "settled" && a.Report?.Provisional == false).Select(attempt => attempt.Report?.Cost).OfType<ConnectorCost>().ToArray();
		var cost = inheritedGaps.Count == 0 && costs.Length > 0 && costs.Length == pricedAttempts.Length && costs.All(c => c.Currency == costs[0].Currency)
			? CombinedPrice(costs) : null;
		long? requests = inheritedGaps.Count == 0 && attempts.Length > 0 && attempts.All(a => a.State == "settled" && a.Report is { Requests: not null, Provisional: false })
			? Sum([.. attempts.Select(a => a.Report!.Requests!.Value)]) : null;
		return new(value, attempts.Any(a => a.State == "pending") ? "pending" : value.TotalTokens is null ? "unavailable" : gaps.Count == 0 ? "complete" : "partial",
			cost, requests, [.. gaps.Order()], partial);
	}
	private static UsagePrice? CombinedPrice(ConnectorCost[] costs) {
		decimal sum = 0;
		foreach (var price in costs) {
			if (price.Amount < 0 || decimal.MaxValue - sum < price.Amount) return null;
			sum += price.Amount;
		}
		return UsagePrice.From(new(sum, costs[0].Currency));
	}

	private static long? Sum(long[] counts) {
		if (counts.Length == 0 || counts.Any(c => c < 0)) return null;
		decimal sum = counts.Sum(c => (decimal)c);
		return sum <= long.MaxValue ? (long)sum : null;
	}

}
