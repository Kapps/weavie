using System.Diagnostics;
using System.Globalization;
using Weavie.Core.Commands;
using Weavie.Workflows;
using Xunit;
using static Weavie.Hosting.Tests.HostCoreWorkflowTests;

namespace Weavie.Hosting.Tests;

// A fresh stage whose agent is on another provider runs with no card, on a process per turn.
public sealed partial class HostCoreWorkflowConversationTests {
	private const string Reviewer = "reviewer-acp";

	private const string Elsewhere = """
		id: conversation
		description: Review on another provider's agent.
		agents:
		  reviewer: { provider: reviewer-acp, model: beta, options: { OPTIONS } }
		stages:
		  - id: review
		    agent: reviewer
		    context: fresh
		    run: { prompt: 'PROMPT' }
		    outputs: { note: text }
		    then:
		      ask: "Accept {{review.note}}?"
		      by: user
		      choices: { approve: done, revise: review }
		""";

	private static Task<ConversationFixture> StartElsewhereAsync(string prompt, string options, string savedControls) =>
		StartElsewhereAsync(prompt, options, savedControls, "model-effort");

	private static async Task<ConversationFixture> StartElsewhereAsync(string prompt, string options, string savedControls, string mode) {
		var fixture = await ConversationFixture.StartAsync(Elsewhere.Replace("PROMPT", prompt, StringComparison.Ordinal).Replace("OPTIONS", options, StringComparison.Ordinal));
		string root = Path.GetDirectoryName(fixture.State(Reviewer))!;
		Directory.CreateDirectory(root);
		File.WriteAllText(Path.Combine(root, "acp-controls.json"), "{\"version\":1,\"providers\":{\"" + Reviewer + "\":{" + savedControls + "}}}");
		fixture.Host.RegisterFakeAcp(Reviewer, mode, root);
		fixture.Session.Workflow.Start("conversation", Json("{}"));
		return fixture;
	}

	private static async Task<string> PausedAsync(ConversationFixture fixture) {
		await Eventually(() => fixture.Session.Workflow.Current!.Phase == WorkflowPhase.Paused);
		return fixture.Session.Workflow.Current!.PausedReason!;
	}

	[Fact]
	public async Task AStageOnAnotherProviderCompletesWithNoCardAndLaterTurnsContinueItsConversation() {
		await using var fixture = await StartElsewhereAsync(Completion, "", "");
		var session = fixture.Session;
		string runId = session.Workflow.Current!.Id;
		await Eventually(() => session.Workflow.Current!.Phase == WorkflowPhase.Asking);
		Assert.Equal("reviewed change", session.Workflow.Current!.Frames[0].Outputs["review"]["note"].Render());
		Assert.DoesNotContain(fixture.Messages, message => Type(message) == "side-conversation-started");
		string kept = session.Workflow.Current.Frames[0].Sessions["review"];
		string transcript = Path.Combine(fixture.State(Reviewer), $"session-transcript-{kept}.log");
		string owner = Path.Combine(fixture.State(Reviewer), kept + ".owner");
		string first = File.ReadAllText(owner);

		// Nobody can reply to the reviewer, so a turn that leaves the stage open pauses the run with what it said.
		session.Workflow.Answer(runId, session.Workflow.Current.Asked!.Id, "revise", "Include cancellation");
		string paused = await PausedAsync(fixture);
		Assert.StartsWith("The agent couldn't finish stage \"review\": its agent ended the turn without completing or failing the stage, saying: echo:", paused, StringComparison.Ordinal);
		Assert.Contains("Include cancellation", Assert.Single(File.ReadAllLines(transcript)), StringComparison.Ordinal);
		Assert.NotEqual(first, File.ReadAllText(owner));
		Assert.Equal(kept, session.Workflow.Current!.Frames[0].Sessions["review"]);

		session.Workflow.Resume(runId);
		await Eventually(() => session.Workflow.Current!.Phase == WorkflowPhase.Asking);
		session.Workflow.Answer(runId, session.Workflow.Current!.Asked!.Id, "approve", "");
		await Eventually(() => session.Workflow.Current!.Phase == WorkflowPhase.Done);
		Assert.DoesNotContain(fixture.Messages, message => Type(message) == "side-conversation-started");
	}

	[Fact]
	public async Task AStageThatReusesOneOnAnotherProviderContinuesThatConversation() {
		string reuse = Elsewhere.Replace("PROMPT", Completion, StringComparison.Ordinal).Replace("OPTIONS", "", StringComparison.Ordinal);
		reuse = reuse[..reuse.IndexOf("    then:", StringComparison.Ordinal)] + """
			  - id: recheck
			    context: { reuse: review }
			    run: { prompt: recheck the fixes }
			""".Replace("\t", "", StringComparison.Ordinal);
		await using var fixture = await ConversationFixture.StartAsync(reuse);
		fixture.Host.RegisterFakeAcp(Reviewer, "model-effort", Path.GetDirectoryName(fixture.State(Reviewer))!);
		fixture.Session.Workflow.Start("conversation", Json("{}"));
		Assert.Contains("saying: echo: recheck the fixes", await PausedAsync(fixture), StringComparison.Ordinal);
		string kept = fixture.Session.Workflow.Current!.Frames[0].Sessions["review"];
		Assert.Contains("recheck the fixes", File.ReadAllText(Path.Combine(fixture.State(Reviewer), $"session-transcript-{kept}.log")), StringComparison.Ordinal);
		Assert.DoesNotContain(fixture.Messages, message => Type(message) == "side-conversation-started");
	}

	[Fact]
	public async Task AStageOnAnotherProviderOpensOnTheUsersDefaultsForItAndTakesItsOwnModelAndOptions() {
		await using var fixture = await StartElsewhereAsync("control-state", "effort: high", "\"fast\":\"true\"");
		Assert.Contains("saying: control state: beta/default/True/high", await PausedAsync(fixture), StringComparison.Ordinal);
	}

	[Fact]
	public async Task AStageOnAnotherProviderPausesUnsentOnAnOptionThatAgentDoesNotAdvertise() {
		await using var fixture = await StartElsewhereAsync(Completion, "nope: high", "");
		Assert.Equal("Stage \"review\" sets option \"nope\", which the agent doesn't advertise; it advertises fast, effort.", await PausedAsync(fixture));
		Assert.Empty(Directory.GetFiles(fixture.State(Reviewer), "session-transcript-*"));
	}

	[Fact]
	public async Task AStageOnAnotherProviderPausesOnASavedDefaultThatAgentNoLongerOffers() {
		await using var fixture = await StartElsewhereAsync(Completion, "", "\"mode\":\"gone\"");
		Assert.Contains($"{Reviewer} no longer offers your saved 'mode' value 'gone'", await PausedAsync(fixture), StringComparison.Ordinal);
	}

	[Theory]
	[InlineData("edit", true, "saying: permission lifecycle: allow")]
	[InlineData("edit", false, "saying: permission lifecycle: reject\n\n(Weavie denied: Protected operation)")]
	[InlineData("switch-mode", true, "saying: permission lifecycle: reject\n\n(Weavie denied: Protected operation)")]
	public async Task AStageOnAnotherProviderIsAllowedWhatTheUsersSettingAllowsAndNeverAModeSwitch(string scenario, bool allowAll, string said) {
		await using var fixture = await ConversationFixture.StartAsync(
			Elsewhere.Replace("PROMPT", "permission-lifecycle:" + scenario, StringComparison.Ordinal).Replace("OPTIONS", "", StringComparison.Ordinal));
		fixture.Host.Settings.Set(Weavie.Core.Configuration.AgentSettings.AllowAllPermissions, System.Text.Json.JsonSerializer.SerializeToElement(allowAll));
		fixture.Host.RegisterFakeAcp(Reviewer, "model-effort", Path.GetDirectoryName(fixture.State(Reviewer))!);
		fixture.Session.Workflow.Start("conversation", Json("{}"));
		Assert.EndsWith(said, await PausedAsync(fixture), StringComparison.Ordinal);
	}

	[Fact]
	public async Task AnAgentWorkingForAnotherSessionCannotConsultAThird() {
		await using var fixture = await StartElsewhereAsync("mcp:consultAgent:{\"provider\":\"conversation-acp\",\"prompt\":\"hi\"}", "", "");
		Assert.Contains("An agent working for another agent's session can't consult a third.", await PausedAsync(fixture), StringComparison.Ordinal);
	}

	[Fact]
	public async Task CancellingTheRunEndsTheOtherProvidersProcess() {
		await using var fixture = await StartElsewhereAsync("hold", "", "");
		var session = fixture.Session;
		int pid = (await HoldingAsync(fixture)).Pid;
		Assert.Equal(Weavie.Core.Sessions.SessionStatus.Working, session.Status.Status);
		session.Workflow.Cancel(session.Workflow.Current!.Id);
		await ExitedAsync(pid);
	}

	// The process holding a turn of the stage's conversation, once that turn has started.
	private static async Task<(string Kept, int Pid)> HoldingAsync(ConversationFixture fixture) {
		string started = Path.Combine(fixture.Session.WorkspaceRoot, "hold-started");
		await Eventually(() => File.Exists(started));
		File.Delete(started);
		string kept = fixture.Session.Workflow.Current!.Frames[0].Sessions["review"];
		return (kept, int.Parse(File.ReadAllText(Path.Combine(fixture.State(Reviewer), kept + ".owner")), CultureInfo.InvariantCulture));
	}

	private static Task ExitedAsync(int pid) => Eventually(() => {
		try {
			using var process = Process.GetProcessById(pid);
			return process.HasExited;
		} catch (ArgumentException) {
			return true;
		}
	});

	[Fact]
	public async Task JumpingToAStageEndsTheOtherProvidersProcessAndTheNextVisitContinuesItsConversation() {
		await using var fixture = await StartElsewhereAsync("hold", "", "");
		var (kept, pid) = await HoldingAsync(fixture);
		fixture.Session.Workflow.Jump(fixture.Session.Workflow.Current!.Id, "review");
		await ExitedAsync(pid);
		var (continued, next) = await HoldingAsync(fixture);
		Assert.Equal(kept, continued);
		Assert.NotEqual(pid, next);
	}

	[Fact]
	public async Task UnloadEndsTheOtherProvidersProcessAndResumeContinuesItsConversationAfterReload() {
		await using var fixture = await StartElsewhereAsync("hold", "", "");
		var (kept, pid) = await HoldingAsync(fixture);
		string runId = fixture.Session.Workflow.Current!.Id;
		Assert.True((await fixture.Host.UnloadSessionAsync("conversation")).Ok);
		await ExitedAsync(pid);
		Assert.True((await fixture.Host.InvokeCommandAsync(fixture.Host.WorkspaceSession.SlotId, SessionCommands.LoadSession,
			new { id = fixture.Host.SlotId("conversation") }, CancellationToken.None)).Ok);
		await Eventually(() => fixture.Host.Core.SessionForTest("conversation") is not null);
		Assert.Equal((runId, WorkflowPhase.Paused), (fixture.Session.Workflow.Current!.Id, fixture.Session.Workflow.Current.Phase));
		await Eventually(() => fixture.Session.Agent.Controls!.ControlState.Ready);
		fixture.Session.Workflow.Resume(runId);
		var (continued, next) = await HoldingAsync(fixture);
		Assert.Equal(kept, continued);
		Assert.NotEqual(pid, next);
	}

	[Fact]
	public async Task AConversationOnAnotherProviderThatCannotBeContinuedIsReplacedWithANotice() {
		await using var fixture = await StartElsewhereAsync(Completion, "", "");
		var session = fixture.Session;
		await Eventually(() => session.Workflow.Current!.Phase == WorkflowPhase.Asking);
		string kept = session.Workflow.Current!.Frames[0].Sessions["review"];
		// Another live process owns the agent's session, so no new one can continue it.
		File.WriteAllText(Path.Combine(fixture.State(Reviewer), kept + ".owner"), Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
		session.Workflow.Answer(session.Workflow.Current.Id, session.Workflow.Current.Asked!.Id, "revise", "Include cancellation");
		Assert.StartsWith("Stage \"review\" lost its conversation: Stage conversation ended: ", await PausedAsync(fixture), StringComparison.Ordinal);
		session.Workflow.Resume(session.Workflow.Current!.Id);
		await Eventually(() => session.Workflow.Current!.Phase == WorkflowPhase.Asking);
		Assert.NotEqual(kept, session.Workflow.Current!.Frames[0].Sessions["review"]);
		await fixture.MessageAsync(message => Type(message) == "notice"
			&& Text(message).StartsWith("Workflow: review opened a new conversation; its earlier one could not be restored:", StringComparison.Ordinal));
	}

	[Theory]
	[InlineData("held-authentication", Completion, "reviewer-acp requires authentication. Open a session with it to sign in.")]
	[InlineData("model-effort", "crash", "Stage \"review\" lost its conversation: Stage conversation ended: The ACP agent closed its output before answering.. Resume to continue.")]
	[InlineData("model-effort", "mcp:showBlock:{\"id\":\"b\",\"title\":\"t\",\"table\":{\"columns\":[{\"name\":\"n\",\"type\":\"number\"}],\"rows\":[[\"7\"]]}}", "The agent couldn't finish stage \"review\": its agent ended the turn without completing or failing the stage, saying: showBlock failed: Blocks are shown only in Weavie's agent pane.")]
	public async Task AStageOnAnotherProviderPausesWithWhatStoppedIt(string mode, string prompt, string reason) {
		await using var fixture = await StartElsewhereAsync(prompt, "", "", mode);
		Assert.Equal(reason, await PausedAsync(fixture));
	}

	[Fact]
	public async Task AnAgentThatOnlyLoadsItsConversationContinuesItWithoutTheReplayedHistory() {
		await using var fixture = await StartElsewhereAsync(Completion, "", "", "flatten-replay");
		var session = fixture.Session;
		await Eventually(() => session.Workflow.Current!.Phase == WorkflowPhase.Asking);
		string kept = session.Workflow.Current!.Frames[0].Sessions["review"];
		session.Workflow.Answer(session.Workflow.Current.Id, session.Workflow.Current.Asked!.Id, "revise", "Include cancellation");
		string paused = await PausedAsync(fixture);
		Assert.Equal(kept, Assert.Single(File.ReadAllLines(Path.Combine(fixture.State(Reviewer), "loads.log"))));
		Assert.Contains("saying: echo:", paused, StringComparison.Ordinal);
		Assert.DoesNotContain("completeStage: Complete.", paused, StringComparison.Ordinal);
	}
}
