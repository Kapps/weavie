using System.Text.Json;
using Weavie.Core.Agents;
using Weavie.Core.Commands;
using Weavie.Core.Configuration;
using Weavie.Core.Sessions;
using Weavie.TestSupport;
using Xunit;

namespace Weavie.Hosting.Tests;

/// <summary>An agent's run of a command that opens a diff or a tab acts on its own session, which no page need show.</summary>
public sealed class HostCoreModelCommandTests {
	private const string Review = "weavie:review";

	[Theory]
	[InlineData(CoreCommands.DiffAgainst, """{"ref":"HEAD"}""")]
	[InlineData(CoreCommands.DiffAgainstHead, "{}")]
	[InlineData(CoreCommands.DiffAgainstParent, "{}")]
	[InlineData(CoreCommands.DiffAgainstBranchBase, "{}")]
	public async Task ADiff_OpensInTheAgentsSession_AndLeavesTheViewedOneAlone(string command, string args) {
		await using var host = await TestHost.StartAsync(TwoCommits);
		var session = await OffScreenAsync(host, "structured");
		Edit(session);
		var viewed = host.WorkspaceSession.EditorSession;

		var result = await RunAsync(session, command, args);

		Assert.True(result.Ok, result.Error);
		Assert.Equal(Review, session.EditorSession.Active);
		Assert.NotNull(session.Changes.Review);
		var opened = Assert.Single(host.Bridge.PostedEvents(session.Address, "editor", "openReview"));
		Assert.Equal(0, opened.GetProperty("viewState").GetProperty("scrollTop").GetDouble());
		Assert.Empty(host.Bridge.PostedEvents(session.Address, "notifications", "show"));
		Assert.Same(viewed, host.WorkspaceSession.EditorSession);
		Assert.Null(host.WorkspaceSession.Changes.Review);
		Assert.Empty(host.Bridge.PostedEvents(host.WorkspaceSession.Address, "editor", "openReview"));
	}

	[Fact]
	public async Task WithNoWindowConnected_TheDiffWaitsForTheNextConnection() {
		await using var host = await TestHost.StartAsync(TwoCommits, sendReady: false);
		var session = host.WorkspaceSession;
		Edit(session);

		var result = await RunAsync(session, CoreCommands.DiffAgainst, """{"ref":"HEAD"}""");

		Assert.True(result.Ok, result.Error);
		host.Bridge.Clear();
		await host.ConnectAsync();
		var restored = host.Bridge.LastEvent(session.Address, "editor", "restore")!.Value.GetProperty("session");
		Assert.Equal(Review, restored.GetProperty("active").GetString());
		Assert.Single(host.Bridge.LastEvent(session.Address, "review", "changes")!.Value.GetProperty("files").EnumerateArray());
	}

	[Fact]
	public async Task WithNoWindowConnected_AChangedFileWaitsAtItsLine() {
		await using var host = await TestHost.StartAsync(TwoCommits, sendReady: false);
		var session = host.WorkspaceSession;
		string path = Edit(session);
		Assert.True((await RunAsync(session, CoreCommands.DiffAgainstHead, "{}")).Ok);

		Assert.True((await RunAsync(session, CoreCommands.ReviewOpen, """{"path":"readme.txt","line":2}""")).Ok);

		host.Bridge.Clear();
		await host.ConnectAsync();
		var restored = host.Bridge.LastEvent(session.Address, "editor", "restore")!.Value.GetProperty("session");
		Assert.Equal(path, restored.GetProperty("active").GetString());
		var file = Assert.Single(restored.GetProperty("open").EnumerateArray(), tab => tab.GetProperty("path").GetString() == path);
		Assert.Equal("""{"line":2}""", file.GetProperty("target").GetRawText());
	}

	[Theory]
	[InlineData("""{"ref":"nope"}""", "'nope' isn't a branch, tag, or commit here.")]
	[InlineData("""{"ref":"HEAD"}""", "No changes against 'HEAD'.")]
	[InlineData("{}", "Pass 'ref': the branch, tag, or commit to diff against.")]
	public async Task ADiffThatCantOpen_TellsTheAgentWhy_AndTheUserNothing(string args, string error) {
		await using var host = await TestHost.StartAsync();
		var session = await OffScreenAsync(host, "structured");

		var result = await RunAsync(session, CoreCommands.DiffAgainst, args);

		Assert.Equal((false, error), (result.Ok, result.Error));
		Assert.Empty(session.EditorSession.Open);
		Assert.Empty(host.Bridge.PostedEvents(session.Address, "notifications", "show"));
	}

	[Fact]
	public async Task TheReviewAndItsFiles_OpenWhereTheyWereAskedFor() {
		await using var host = await TestHost.StartAsync();
		var session = await OffScreenAsync(host, "structured");
		string path = Edit(session);
		Assert.Equal("This session has no changes to review.", (await RunAsync(session, CoreCommands.ReviewOpen, "{}")).Error);
		Assert.True((await RunAsync(session, CoreCommands.DiffAgainstHead, "{}")).Ok);

		// The embedded Claude sends the line as a string.
		Assert.True((await RunAsync(session, CoreCommands.ReviewOpen, """{"path":"readme.txt","line":"2"}""")).Ok);

		var file = Assert.Single(host.Bridge.PostedEvents(session.Address, "editor", "openReviewFile"));
		Assert.Equal((path, 2), (file.GetProperty("path").GetString(), file.GetProperty("line").GetInt32()));
		Assert.Equal(path, session.EditorSession.Active);
		Assert.Equal("'other.txt' isn't in the review.", (await RunAsync(session, CoreCommands.ReviewOpen, """{"path":"other.txt"}""")).Error);

		Assert.True((await RunAsync(session, CoreCommands.ReviewOpen, "{}")).Ok);
		Assert.Equal(Review, session.EditorSession.Active);
		// Reopening the review keeps the user's place in it.
		var reopened = host.Bridge.LastEvent(session.Address, "editor", "openReview")!.Value;
		Assert.Equal(JsonValueKind.Null, reopened.GetProperty("viewState").ValueKind);
	}

	[Fact]
	public async Task ADeletedFile_OpensInTheReviewTab() {
		await using var host = await TestHost.StartAsync();
		var session = await OffScreenAsync(host, "structured");
		string path = Path.Combine(session.WorkspaceRoot, "readme.txt");
		File.Delete(path);
		Assert.True((await RunAsync(session, CoreCommands.DiffAgainstHead, "{}")).Ok);

		Assert.True((await RunAsync(session, CoreCommands.ReviewOpen, """{"path":"readme.txt","line":1}""")).Ok);

		var location = host.Bridge.LastEvent(session.Address, "editor", "openReview")!.Value.GetProperty("viewState").GetProperty("location");
		Assert.Equal((path, 1), (location.GetProperty("path").GetString(), location.GetProperty("line").GetInt32()));
		Assert.Equal([Review], session.EditorSession.Open.Select(tab => tab.Path));
	}

	[Fact]
	public async Task TheOverviewAndTheNewestPlan_OpenInTheAgentsSession() {
		await using var host = await TestHost.StartAsync();
		var session = await OffScreenAsync(host, "structured");
		Assert.Equal("This session has no completed plan.", (await RunAsync(session, CoreCommands.OpenAgentPlan, "{}")).Error);
		Submit(host, session, FakeStructuredAgentProvider.PlanPrompt);
		Submit(host, session, FakeStructuredAgentProvider.SidePlanPrompt);

		Assert.True((await RunAsync(session, CoreCommands.ReviewOverview, "{}")).Ok);
		Assert.Equal(Review, session.EditorSession.Active);
		Assert.True((await RunAsync(session, CoreCommands.OpenAgentPlan, "{}")).Ok);

		Assert.Equal("plan", Assert.Single(session.EditorSession.Open, tab => tab.Path == session.EditorSession.Active).Kind);
		// A side conversation's newer plan isn't the one to open.
		var plan = Assert.Single(host.Bridge.PostedEvents(session.Address, "editor", "agentPlan"));
		Assert.Equal(AgentPaneIdentity.ItemKey("structured", null, "thread-fake", "turn-1", "plan-1"), plan.GetProperty("id").GetString());
	}

	[Fact]
	public async Task ACard_OpensByItsId_InTheAgentsSession() {
		using var state = new TempDirectory("weavie-model-card");
		await using var host = await TestHost.StartAsync();
		host.Settings.Set(AgentSettings.PaneCoalesceMs, JsonSerializer.SerializeToElement(0L));
		host.RegisterFakeAcp("fake-acp", "", state.Path);
		var session = await OffScreenAsync(host, "fake-acp");
		await Wait.UntilAsync(() => session.Agent.Controls!.ControlState.Ready);
		session.Agent.Structured!.Submit(AgentTurnSubmission.Prompt($"block:claude:showBlock:{AcpDashboardTests.Chart("p95")}"));
		await Wait.UntilAsync(() => session.Agent.Output.View("fake-acp", null).Dashboard("rollout") is not null);

		var opened = await RunAsync(session, CoreCommands.OpenAgentCard, """{"kind":"dashboard","dashboardId":"rollout"}""");
		var missing = await RunAsync(session, CoreCommands.OpenAgentCard, """{"kind":"dashboard","dashboardId":"gone"}""");
		var unnamed = await RunAsync(session, CoreCommands.OpenAgentCard, "{}");

		Assert.True(opened.Ok, opened.Error);
		Assert.Equal(AgentDashboards.TabPath(null, "rollout"), Assert.Single(session.EditorSession.Open).Path);
		Assert.StartsWith("This session has no such card.", missing.Error, StringComparison.Ordinal);
		Assert.StartsWith("Name the card by 'kind'", unnamed.Error, StringComparison.Ordinal);
	}

	[Fact]
	public async Task AnAddress_OpensInTheAgentsSession_UnlessItsServiceNeedsConnecting() {
		await using var host = await TestHost.StartAsync();
		var session = await OffScreenAsync(host, "structured");

		Assert.True((await RunAsync(session, CoreCommands.OpenUrl, """{"url":"http://localhost:5173/"}""")).Ok);
		Assert.Contains("http://localhost:5173/", session.EditorSession.Active, StringComparison.Ordinal);
		string? active = session.EditorSession.Active;

		var file = await RunAsync(session, CoreCommands.OpenUrl, """{"url":"file:///etc/passwd"}""");
		var unnamed = await RunAsync(session, CoreCommands.OpenUrl, "{}");
		var notion = await RunAsync(session, CoreCommands.OpenUrl, """{"url":"https://www.notion.so/Plan-0123456789abcdef0123456789abcdef"}""");

		Assert.Equal("'file:///etc/passwd' isn't an http(s) address.", file.Error);
		Assert.Equal("Pass 'url': the http(s) address to open.", unnamed.Error);
		Assert.StartsWith("Opening this needs Notion connected.", notion.Error, StringComparison.Ordinal);
		Assert.Null(host.Platform.LastOpenedUrl);
		Assert.Equal(active, session.EditorSession.Active);
	}

	[Fact]
	public async Task AnyOtherPageCommand_SaysNoWindowIsShowingTheSession() {
		await using var host = await TestHost.StartAsync();
		var session = await OffScreenAsync(host, "structured");

		var result = await RunAsync(session, CoreCommands.ReviewToggleFile, "{}");

		Assert.False(result.Ok);
		Assert.Contains("no window is showing it", result.Error, StringComparison.Ordinal);
	}

	private static async Task<HostSession> OffScreenAsync(TestHost host, string provider) {
		var created = await host.CreateSessionAsync(new NewSessionRequest { Branch = "agent", Base = "main", AgentProviderId = provider });
		Assert.True(created.Ok, created.Error);
		host.SelectWorkspaceSession();
		host.Bridge.Clear();
		return host.Session("agent");
	}

	private static async Task<CommandResult> RunAsync(HostSession session, string command, string args) {
		var execution = await session.Commands.PrepareModelInvocationAsync(command, args, CancellationToken.None);
		await execution.CompleteAsync(CancellationToken.None);
		return execution.Result;
	}

	private static string Edit(HostSession session) {
		string path = Path.Combine(session.WorkspaceRoot, "readme.txt");
		File.WriteAllText(path, "hello\nworld\n");
		return path;
	}

	private static void Submit(TestHost host, HostSession session, string prompt) =>
		host.SessionEvent(session, "agent", "submit",
			new { id = "", prompt, kind = "prompt", commandName = "", attachmentIds = Array.Empty<string>() });

	private static void TwoCommits(string repo) {
		File.WriteAllText(Path.Combine(repo, "second.txt"), "second\n");
		TempGitRepo.Run(repo, "add", "-A");
		TempGitRepo.Run(repo, "commit", "-m", "second");
	}
}
