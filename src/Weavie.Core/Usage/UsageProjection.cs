using Weavie.Core.Connectors;
using Weavie.Core.Inference;

namespace Weavie.Core.Usage;

/// <summary>An exact decimal amount suitable for display without binary floating-point rounding.</summary>
public sealed record UsagePrice(string Amount, string Currency) {
	internal static UsagePrice From(ConnectorCost cost) => new(cost.Amount.ToString(System.Globalization.CultureInfo.InvariantCulture), cost.Currency);
}

/// <summary>One activity, provider and model's share of a scope.</summary>
public sealed record UsageContribution(string Activity, string Provider, string? Model, int Count, UsageFigures Figures);

/// <summary>
/// Tokens and cost each carry their own coverage: complete, partial (a lower bound) or unavailable. A component named
/// in <paramref name="PartialComponents"/> is a lower bound.
/// </summary>
public sealed record UsageFigures(InferenceUsage Tokens, string Coverage, UsagePrice? Cost, string CostCoverage, long? Requests, IReadOnlyList<string> Gaps,
	IReadOnlyList<string> PartialComponents);

/// <summary>A named run, visit or session subtotal with ranked contributing activities.</summary>
public sealed record UsageSummary(string? Run, int Visit, UsageFigures Figures, IReadOnlyList<UsageContribution> Contributors);

/// <summary>One turn in the selected visit, in dispatch order.</summary>
public sealed record UsageTurn(int Number, string Provider, string? Model, UsageFigures Figures);

/// <summary>A ranked workflow or non-workflow subtotal for the session indicator.</summary>
public sealed record UsageSubtotal(string Label, UsageFigures Figures);

/// <summary>The local evidence for one open usage preview.</summary>
public sealed record UsageInspection(UsageSummary? Summary, VisitTiming? Timing, IReadOnlyList<UsageSubtotal> Subtotals, IReadOnlyList<UsageTurn> Turns);

/// <summary>A revision of the session account with its run and visit subtotals.</summary>
public sealed record UsageProjection(long Revision, UsageSummary Session, IReadOnlyList<UsageSummary> Scopes) {
	/// <summary>The observed activity within each visit.</summary>
	public VisitTiming[] Timings { get; init; } = [];

	internal static UsageProjection Build(long revision, ModelAttempt[] attempts, IReadOnlyList<string> gaps, Func<UsageOwner, IReadOnlyList<string>> scopeGaps, IReadOnlyDictionary<(string, int), int> parents) {
		var groups = attempts.SelectMany(attempt => ScopesOf(attempt.Owner, parents).Select(scope => (scope, attempt)))
			.GroupBy(pair => pair.scope, pair => pair.attempt);
		return new(revision, Summary(null, 0, attempts, gaps),
			[.. groups.Select(group => Summary(group.Key.Run, group.Key.Visit, [.. group], scopeGaps(group.Key)))
				.OrderByDescending(scope => scope.Figures.Tokens.TotalTokens)]);
	}

	private static IEnumerable<UsageOwner> ScopesOf(UsageOwner owner, IReadOnlyDictionary<(string, int), int> parents) {
		if (owner.Run is { } run) {
			for (int id = owner.Visit; id > 0; id = parents.GetValueOrDefault((run, id))) yield return new(run, id);
		}
		yield return new(owner.Run, owner.Visit == -1 ? -1 : 0);
	}

	private static UsageSummary Summary(string? run, int visit, ModelAttempt[] attempts, IReadOnlyList<string> gaps) => new(run, visit,
		Figures(attempts, gaps), [.. attempts.GroupBy(attempt => (attempt.Activity, attempt.Source.Provider, Model: attempt.Report?.Model ?? attempt.Source.Model))
			.Select(group => new UsageContribution(group.Key.Activity, group.Key.Provider, group.Key.Model, group.Count(), Figures([.. group], [])))
			.OrderByDescending(row => row.Figures.Tokens.TotalTokens)]);

	internal static UsageFigures Figures(ModelAttempt[] attempts, IReadOnlyList<string> inheritedGaps) {
		var gaps = inheritedGaps.ToHashSet(StringComparer.Ordinal);
		var tokens = new List<InferenceUsage>();
		var costs = new List<ConnectorCost>();
		// Each gap names what is missing, so the preview lists them after "Not reported:".
		foreach (var attempt in attempts) {
			string name = char.ToLowerInvariant(attempt.Activity[0]) + attempt.Activity[1..];
			if (attempt.State == "opaque") gaps.Add(name + " usage");
			else if (attempt.State == "conflict") gaps.Add(name + " tokens (conflicting reports)");
			else if (attempt.State == "pending") gaps.Add(name + " tokens (pending)");
			else if (attempt.Report?.Provisional == true) gaps.Add(name + " tokens (provisional)");
			else if (attempt.State == "unresolved") gaps.Add(name + " tokens (interrupted)");
			else if (attempt.Report?.Tokens?.TotalTokens is null) gaps.Add(name + " tokens");
			if (attempt is not { State: "settled", Report: { Provisional: false } report }) continue;
			if (report.Tokens is { } reported) tokens.Add(reported);
			if (report.Cost is { } cost) costs.Add(cost);
		}
		// A component that some counted reports leave out, or that sits beside a gap, is the lower bound of what it sums.
		var partial = new List<string>();
		long? Component(string name, Func<InferenceUsage, long?> read) {
			long[] known = [.. tokens.Select(read).OfType<long>()];
			if (known.Length > 0 && (known.Length != tokens.Count || gaps.Count > 0)) partial.Add(name);
			return Sum(known);
		}
		var value = new InferenceUsage {
			TotalTokens = Sum([.. tokens.Select(t => t.TotalTokens).OfType<long>()]),
			InputTokens = Component("inputTokens", t => t.InputTokens),
			OutputTokens = Component("outputTokens", t => t.OutputTokens),
			CachedInputTokens = Component("cachedInputTokens", t => t.CachedInputTokens),
			CachedWriteTokens = Component("cachedWriteTokens", t => t.CachedWriteTokens),
			ThoughtTokens = Component("thoughtTokens", t => t.ThoughtTokens),
			FreshInputTokens = Component("freshInputTokens", t => t.FreshInputTokens),
		};
		var price = costs.Count > 0 && costs.All(c => c.Currency == costs[0].Currency) ? CombinedPrice(costs) : null;
		string costCoverage = price is null ? "unavailable" : costs.Count == attempts.Length && inheritedGaps.Count == 0 ? "complete" : "partial";
		long? requests = inheritedGaps.Count == 0 && attempts.Length > 0 && attempts.All(a => a.State == "settled" && a.Report is { Requests: not null, Provisional: false })
			? Sum([.. attempts.Select(a => a.Report!.Requests!.Value)]) : null;
		return new(value, attempts.Any(a => a.State == "pending") ? "pending" : value.TotalTokens is null ? "unavailable" : gaps.Count == 0 ? "complete" : "partial",
			price, costCoverage, requests, [.. gaps.Order()], partial);
	}

	private static UsagePrice? CombinedPrice(List<ConnectorCost> costs) {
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
