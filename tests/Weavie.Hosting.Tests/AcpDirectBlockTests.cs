using System.Text.Json;
using Weavie.Core.Agents;
using Xunit;

namespace Weavie.Hosting.Tests;

/// <summary>A block operation applied with no tool call of the agent's lands on a row of its own, at once.</summary>
public sealed class AcpDirectBlockTests {
	private const string Chart = """{"id":"p95","title":"p95 latency","chart":{"kind":"line","x":{"type":"number"},"series":[{"name":"now","points":[[1,318]]}]}}""";
	private const string Append = """{"id":"p95","append":{"series":[{"name":"now","points":[[2,344]]}],"keep":5}}""";

	[Fact]
	public async Task BetweenTurns_TheBlockTakesItsOwnRowAtTheLastTurn_AndAnUpdateAddsNone() {
		await using var fixture = await AcpAgentSessionFixture.StartedAsync();
		await fixture.TurnAsync("alpha", 1);

		Assert.True(Apply(fixture, Chart, show: true));
		int rows = fixture.Rows().Count;
		Assert.True(Apply(fixture, Append, show: false));

		var row = Assert.Single(fixture.Rows(), message => message.BlockId == "p95");
		Assert.Equal(("item-completed", "script-block:p95", "block", "chart", "p95 latency", "1"),
			(row.Type, row.ItemId, row.ItemType, row.Category, row.Summary, row.TurnId));
		Assert.Equal(rows, fixture.Rows().Count);
		Assert.Equal([318, 344], fixture.Session.Output.Block("fake", null, "p95")!.Chart!.Series[0].Points.Select(point => point[1].Number!.Value));
		var saved = fixture.Sessions.ReadMessages("fake", fixture.Workspace);
		Assert.Equal("p95", Assert.Single(fixture.Sessions.ReadBlocks("fake", fixture.Workspace, saved)).Block.Id);
		Assert.False(Apply(fixture, Chart, show: true, current: null));
	}

	[Fact]
	public async Task MidTurn_TheBlockLandsInTheRunningTurn_AndOutlivesIt() {
		await using var fixture = await AcpAgentSessionFixture.StartedAsync();
		fixture.Submit("hold");
		await fixture.WaitForHeldToolAsync();

		Assert.True(Apply(fixture, Chart, show: true));
		File.WriteAllText(Path.Combine(fixture.Workspace, "release-hold"), string.Empty);
		await fixture.WaitForMessageAsync(message => message.Type == "turn-completed");

		var row = Assert.Single(fixture.Rows(), message => message.BlockId == "p95");
		Assert.Equal(("script-block:p95", "block", "1"), (row.ItemId, row.ItemType, row.TurnId));
		Assert.NotNull(fixture.Session.Output.Block("fake", null, "p95"));
	}

	[Fact]
	public async Task Rewind_KeepsABlockShownBeforeItsCut_AndDropsALaterOne() {
		await using var fixture = await AcpAgentSessionFixture.StartedAsync();
		await fixture.TurnAsync("alpha", 1);
		Assert.True(Apply(fixture, Chart.Replace("p95", "kept", StringComparison.Ordinal), show: true));
		await fixture.TurnAsync("bravo", 2);
		Assert.True(Apply(fixture, Chart.Replace("p95", "dropped", StringComparison.Ordinal), show: true));
		await fixture.WaitForControlsAsync(state => state.Rewindable);

		await fixture.Session.RewindBeforeAsync("2");
		await fixture.WaitForSnapshotAsync();

		Assert.NotNull(fixture.Session.Output.Block("fake", null, "kept"));
		Assert.Null(fixture.Session.Output.Block("fake", null, "dropped"));
		Assert.Equal(["kept"], fixture.Rows().Where(message => message.ItemType == "block").Select(message => message.BlockId));
	}

	[Fact]
	public async Task WhileARewindIsStaged_NothingChanges() {
		await using var fixture = AcpAgentSessionFixture.CreateHeldForkAdapter(authenticationRequired: false);
		await fixture.StartAsync();
		await fixture.TurnAsync("alpha", 1);
		await fixture.TurnAsync("bravo", 2);
		var rewind = fixture.Session.RewindBeforeAsync("2");
		while (!File.Exists(Path.Combine(fixture.Workspace, "fork-started"))) await Task.Delay(20);

		Assert.False(Apply(fixture, Chart, show: true));

		File.WriteAllText(Path.Combine(fixture.Workspace, "release-fork"), string.Empty);
		await rewind;
		Assert.Null(fixture.Session.Output.Block("fake", null, "p95"));
		Assert.DoesNotContain(fixture.Rows(), message => message.BlockId == "p95");
		// The rewind completes once the fork is committed; a block lands only once the fork finishes opening.
		await fixture.WaitForControlsAsync(state => !state.Ready);
		await fixture.WaitForControlsAsync(state => state.Ready);
		Assert.True(Apply(fixture, Chart, show: true));
	}

	[Fact]
	public async Task BeforeTheConversationIsReady_NothingChanges() {
		await using var fixture = AcpAgentSessionFixture.CreateHeldAuthenticationAdapter();
		fixture.Start();
		await fixture.WaitForMessageAsync(message => message.Type == "authentication-requested");

		Assert.False(Apply(fixture, Chart, show: true));
		Assert.Null(fixture.Session.Output.Block("fake", null, "p95"));
	}

	[Fact]
	public async Task ShowsIntoADashboard_CreateItOnce_AndPointAtItsRow() {
		await using var fixture = await AcpAgentSessionFixture.StartedAsync();
		await fixture.TurnAsync("alpha", 1);

		Assert.True(Apply(fixture, AcpDashboardTests.Chart("p95"), show: true));
		await fixture.TurnAsync("bravo", 2);
		Assert.True(Apply(fixture, AcpDashboardTests.Chart("errors"), show: true));

		var rows = fixture.Rows();
		var marker = Assert.Single(rows, row => row.ItemType == AgentDashboards.ItemType);
		Assert.Equal(("dashboard:rollout", "Checkout rollout", "1"), (marker.ItemId, marker.Summary, marker.TurnId));
		Assert.Equal([("script-block:p95", "dashboard:rollout", null), ("script-block:errors", "dashboard:rollout", "added to Checkout rollout")],
			rows.Where(row => row.ItemType == "block").Select(row => (row.ItemId!, row.ParentItemId!, row.Text)));
	}

	[Fact]
	public async Task ARepinnedFinding_KeepsItsRow_AndSaysWhatChangedOnAnother() {
		await using var fixture = await AcpAgentSessionFixture.StartedAsync();
		await fixture.TurnAsync("alpha", 1);
		IStructuredAgentBlocks blocks = fixture.Session;
		AgentBlockOperation Pin(string json) => AgentBlockRules.Pin(
			JsonSerializer.Deserialize(json, AgentBlockJson.Default.AgentFindingRequest)!, blocks.Find("cause"), WalkthroughCapture.None.Begin(), false);

		Assert.True(blocks.Apply(Pin("""{"id":"cause","title":"It races."}""")));
		Assert.True(blocks.Apply(Pin("""{"id":"cause","title":"It does not race.","change":"A lock was there all along."}""")));

		var rows = fixture.Rows().Where(row => row.BlockId == "cause").ToList();
		Assert.Equal(["block", AgentBlockReferences.FindingUpdate], rows.Select(row => row.ItemType));
		Assert.Equal(("script-block:cause", "A lock was there all along."), (rows[0].ItemId, rows[1].Text));
		Assert.StartsWith("script-block:cause:", rows[1].ItemId, StringComparison.Ordinal);
		Assert.Equal("It does not race.", blocks.Find("cause")!.Title);
	}

	private static bool Apply(AcpAgentSessionFixture fixture, string json, bool show) =>
		Apply(fixture, json, show, ((IStructuredAgentBlocks)fixture.Session).Find(JsonDocument.Parse(json).RootElement.GetProperty("id").GetString()!));

	// Validated against <paramref name="current"/>, as a call that read the block before another changed it.
	private static bool Apply(AcpAgentSessionFixture fixture, string json, bool show, AgentBlock? current) => ((IStructuredAgentBlocks)fixture.Session).Apply(
		AgentBlockRules.Validate(JsonSerializer.Deserialize(json, AgentBlockJson.Default.AgentBlockRequest)!, current, show));
}
