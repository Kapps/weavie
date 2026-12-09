using Weavie.Core.Inference;
using Weavie.Core.Sessions;
using Weavie.Core.Usage;
using Weavie.TestSupport;
using Xunit;

namespace Weavie.Core.Tests;

public sealed class SessionUsageAccountTests : IDisposable {
	private readonly TempDirectory _dir = new();
	private AcpSessionStore Store => new(_dir.Combine("usage.db"));
	private SessionUsageAccount Open(bool structured) => new(Store, "session", _dir.Path, TimeProvider.System, structured, false);
	private static ModelAttempt Receipt(string id, UsageOwner owner, long tokens, bool fresh) =>
		new(id, owner, "Agent turn", new("agent", "model", "conversation", fresh), "settled", new(new() { TotalTokens = tokens }, null, "model", null));

	[Fact]
	public void AmbiguousRepeatedReadingsKeepOneSessionBoundAcrossVisitsAndReopen() {
		var account = Open(true);
		var first = Receipt("first", new("run", 1), 600, true);
		account.Record(first);
		account.Record(first);
		account.Record(Receipt("second", new("run", 2), 1000, false));
		account.Record(Receipt("third", UsageOwner.Outside, 250, true) with { Source = new("another", null, "independent", true) });
		var snapshot = Open(true).Snapshot;
		Assert.Equal(1250, snapshot.Session.Figures.Tokens.TotalTokens);
		Assert.Equal("partial", snapshot.Session.Figures.Coverage);
		Assert.Equal(1000, snapshot.Scopes.Single(s => s is { Run: "run", Visit: 0 }).Figures.Tokens.TotalTokens);
		Assert.Null(snapshot.Scopes.Single(s => s.Visit == 2).Figures.Tokens.TotalTokens);
		Assert.Equal(250, snapshot.Scopes.Single(s => s.Run is null).Figures.Tokens.TotalTokens);
	}

	[Fact]
	public void ProvisionalReadingSurvivesInterruptionWithoutBecomingALowerBound() {
		var account = Open(true);
		var receipt = Receipt("a", UsageOwner.Outside, 400, true);
		var interim = receipt with { State = "pending", Report = receipt.Report! with { Provisional = true } };
		account.Record(interim);
		Assert.Null(account.Snapshot.Session.Figures.Tokens.TotalTokens);
		var restored = Open(true);
		Assert.True(Assert.Single(restored.Snapshot.Session.Contributors).LastReading!.Provisional);
		restored.Record(Receipt("a", UsageOwner.Outside, 600, true));
		Assert.Equal(600, restored.Snapshot.Session.Figures.Tokens.TotalTokens);
	}

	[Fact]
	public void ACrashBeforeReceiptIsUnresolvedAndAMatchingFinalSettlesExactlyOnce() {
		var pending = Receipt("attempt", UsageOwner.Outside, 600, true) with { State = "pending", Report = null };
		Open(true).Record(pending);
		var restored = Open(true);
		Assert.Equal("unavailable", restored.Snapshot.Session.Figures.Coverage);
		var final = pending with { State = "settled", Report = new(new() { TotalTokens = 600 }, null, null, null) };
		restored.Record(final);
		restored.Record(pending);
		restored.Record(final);
		Assert.Equal(600, restored.Snapshot.Session.Figures.Tokens.TotalTokens);
		restored.Record(final with { Report = new(new() { TotalTokens = 400 }, null, null, null) });
		Assert.Null(restored.Snapshot.Session.Figures.Tokens.TotalTokens);
		Assert.Contains("Agent turn has conflicting final reports", restored.Snapshot.Session.Figures.Gaps);
	}

	[Fact]
	public async Task NestedProviderDelegationRecordsItsPhysicalCallsOnly() {
		var dispatch = new ModelDispatch(Open(true), new("run", 4), "Decision");
		static Task<InferenceProviderResult> Provider() => Task.FromResult<InferenceProviderResult>(
			new InferenceProviderSuccess { ModelId = "actual", OutputJson = "{}", Usage = new() { TotalTokens = 1650 } });
		await dispatch.ThroughProviderAsync("router", () => dispatch.ThroughProviderAsync("agent", async () => {
			await dispatch.SendAsync(new("agent", "reviewer", "", true), Provider, _ => new(new() { TotalTokens = 1400 }, new(0.12m, "USD"), "reviewer", null));
			await dispatch.SendAsync(new("other", "consultant", "", true), Provider, _ => new(new() { TotalTokens = 250 }, new(0.05m, "USD"), "consultant", null));
			return await Provider();
		}));
		var result = Open(true).Snapshot.Session;
		Assert.Equal("complete", result.Figures.Coverage);
		Assert.Equal(1650, result.Figures.Tokens.TotalTokens);
		Assert.Equal(new UsagePrice("0.17", "USD"), result.Figures.Cost);
		Assert.Equal(2, result.Contributors.Count);
		Assert.Null(result.Figures.Requests);
	}

	[Fact]
	public void OlderSessionWithoutAPaneJournalMarksItsLifetimeUsageIncomplete() {
		var account = Store.AttachUsage("session", _dir.Path, TimeProvider.System, true, true);
		account.Record(Receipt("known", UsageOwner.Outside, 250, true));
		Assert.Equal("partial", account.Snapshot.Session.Figures.Coverage);
		Assert.Contains("Earlier session work has no usage records", Open(true).Snapshot.Session.Figures.Gaps);
	}

	[Fact]
	public void TerminalHistoryRemainsIncompleteAfterSwitchingProvidersAndDeletingClearsTheAccount() {
		Open(false);
		var account = Open(true);
		account.Record(Receipt("a", UsageOwner.Outside, 0, true));
		Assert.Equal(0, account.Snapshot.Session.Figures.Tokens.TotalTokens);
		Assert.Equal("partial", account.Snapshot.Session.Figures.Coverage);
		Store.ClearWorkspace(_dir.Path);
		Assert.Empty(Open(true).Snapshot.Session.Contributors);
	}

	[Fact]
	public void LateReceiptFollowsReloadAndCannotRecreateADeletedAccount() {
		var store = Store;
		SessionUsageAccount Attach() => store.AttachUsage("session", _dir.Path, TimeProvider.System, true, false);
		var original = Attach();
		var receipt = Receipt("a", new("run", 1), 400, true);
		original.Record(receipt with { State = "pending", Report = null });
		original.Detach();
		var reopened = Attach();
		original.Record(receipt);
		Assert.Equal(400, reopened.Snapshot.Session.Figures.Tokens.TotalTokens);
		store.ClearWorkspace(_dir.Path);
		Attach();
		original.Record(Receipt("late", new("run", 2), 200, true));
		Assert.Empty(Open(true).Snapshot.Session.Contributors);
	}

	[Fact]
	public void AnUnassignedCallCannotMakeEitherVisitLookFullyPriced() {
		var account = Open(true);
		var first = Receipt("a", new("run", 1), 250, true);
		var unknown = Receipt("b", new("run", 0), 80, true) with { Source = new("agent", null, "other", true) };
		first = first with { Report = first.Report! with { Cost = new(0.15m, "USD") } };
		account.Record(first);
		account.Record(unknown with { Report = unknown.Report! with { Cost = new(0.03m, "USD") } });
		Assert.Equal("complete", account.Snapshot.Session.Figures.Coverage);
		Assert.Equal(new UsagePrice("0.18", "USD"), account.Snapshot.Session.Figures.Cost);
		var preview = account.Inspect(new("run", 1));
		Assert.Equal("partial", preview.Summary!.Figures.Coverage);
		Assert.Equal(250, preview.Summary.Figures.Tokens.TotalTokens);
		Assert.Null(preview.Summary.Figures.Cost);
		Assert.Equal(new UsagePrice("0.15", "USD"), Assert.Single(preview.Turns).Figures.Cost);
	}

	[Fact]
	public void WallClockPartitionsConcurrentToolsAndWaitsOnce() {
		var owner = new UsageOwner("run", 1);
		var periods = UsageTimeline.Partition([new("a", owner, "Tools active", 5, 15), new("b", owner, "Tools active", 10, 20),
			new("wait", owner, "Waiting", 12, 17)], 0, 25);
		long Time(string kind) => periods.Where(s => s.Kind == kind).Sum(s => s.End!.Value - s.Start);
		Assert.Equal(10, Time("Tools active"));
		Assert.Equal(5, Time("Tools active + Waiting"));
		Assert.Equal(10, Time("Unclassified"));
	}

	public void Dispose() => _dir.Dispose();
}
