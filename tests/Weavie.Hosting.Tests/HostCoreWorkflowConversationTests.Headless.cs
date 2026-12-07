using System.Diagnostics;
using System.Globalization;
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

	private static async Task<ConversationFixture> StartElsewhereAsync(string prompt, string options, string savedControls) {
		var fixture = await ConversationFixture.StartAsync(Elsewhere.Replace("PROMPT", prompt, StringComparison.Ordinal).Replace("OPTIONS", options, StringComparison.Ordinal));
		string root = Path.GetDirectoryName(fixture.State(Reviewer))!;
		Directory.CreateDirectory(root);
		File.WriteAllText(Path.Combine(root, "acp-controls.json"), "{\"version\":1,\"providers\":{\"" + Reviewer + "\":{" + savedControls + "}}}");
		fixture.Host.RegisterFakeAcp(Reviewer, "model-effort", root);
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
		await Eventually(() => File.Exists(Path.Combine(session.WorkspaceRoot, "hold-started")));
		Assert.Equal(Weavie.Core.Sessions.SessionStatus.Working, session.Status.Status);
		string kept = session.Workflow.Current!.Frames[0].Sessions["review"];
		int pid = int.Parse(File.ReadAllText(Path.Combine(fixture.State(Reviewer), kept + ".owner")), CultureInfo.InvariantCulture);
		session.Workflow.Cancel(session.Workflow.Current.Id);
		await Eventually(() => {
			try {
				using var process = Process.GetProcessById(pid);
				return process.HasExited;
			} catch (ArgumentException) {
				return true;
			}
		});
	}
}
