using Weavie.Core.Commands;
using Weavie.Workflows;
using Xunit;
using static Weavie.Hosting.Tests.HostCoreWorkflowTests;

namespace Weavie.Hosting.Tests;

public sealed partial class HostCoreWorkflowConversationTests {

	[Theory]
	[InlineData("finish")]
	[InlineData("cancel-review")]
	[InlineData("cancel-draft")]
	public async Task WorkflowEndPrecedesCancellationOfAnUnansweredStageQuestion(string end) {
		await using var fixture = await ConversationFixture.StartAsync("""
			id: conversation
			description: Carry a question into review.
			stages:
			  - id: draft
			    context: fresh
			    run: { prompt: hold-after-question }
			  - id: review
			    run: { prompt: review the change }
			""");
		var workflow = fixture.Session.Workflow;
		workflow.Start("conversation", Json("{}"));
		await fixture.MessageAsync(message => Type(message) == "input-requested");
		if (end != "cancel-draft") {
			File.WriteAllText(Path.Combine(fixture.Session.WorkspaceRoot, "release-hold"), "");
			await fixture.ReplyAsync(null, "review the change");
		}
		if (end == "finish") workflow.CompleteStage(Json("{}"), "Reviewed");
		else workflow.Cancel(workflow.Current!.Id);

		await fixture.MessageAsync(message => Type(message) == "input-resolved");
		await fixture.MessageAsync(message => Type(message) == "workflow-run-end");
		Assert.Equal(["workflow-run-end", "input-resolved"],
			fixture.Messages.Select(Type).Where(type => type is "workflow-run-end" or "input-resolved"));
	}

	[Fact]
	public async Task AStagesOwnConversationIsMarkedAsTheWorkflowsAndASideQuestionIsNot() {
		await using var fixture = await ConversationFixture.StartAsync(Review.Replace("CONTEXT", "fresh", StringComparison.Ordinal));
		string child = await fixture.StartReviewAsync();
		fixture.Session.Agent.SideConversations!.AskAside(false, Weavie.Core.Agents.AgentTurnSubmission.Prompt("a side question"));
		var aside = await fixture.MessageAsync(message => Type(message) == "side-conversation-started" && Conversation(message) != child);

		var stage = Assert.Single(fixture.Messages, message => Type(message) == "side-conversation-started" && Conversation(message) == child);
		Assert.Equal("workflow", stage.GetProperty("category").GetString());
		Assert.Equal(System.Text.Json.JsonValueKind.Null, aside.GetProperty("category").ValueKind);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task RewindClosesAnIdleStageAndPausesIt(bool laterTurn) {
		await using var fixture = await ConversationFixture.StartAsync(Review.Replace("CONTEXT", "fresh", StringComparison.Ordinal));
		string child = await fixture.StartReviewAsync();
		await fixture.MessageAsync(message => Type(message) == "turn-completed" && Conversation(message) == child);
		if (laterTurn) {
			fixture.Session.SendAgentPrompt("main second turn");
			await fixture.ReplyAsync(null, "echo: main second turn");
			await fixture.MessageAsync(message => Type(message) == "turn-completed" && Conversation(message) is null && message.GetProperty("turnId").GetString() == "2");
		}
		await fixture.Session.Agent.Rewind!.RewindBeforeAsync(laterTurn ? "2" : "1");
		await Eventually(() => fixture.Session.Workflow.Current!.Phase == WorkflowPhase.Paused);
		Assert.Throws<InvalidOperationException>(() => fixture.Send(child, "closed stage input"));
	}

	[Fact]
	public async Task ProcessRestartPausesTheStageAndResumeContinuesItsConversation() {
		await using var fixture = await ConversationFixture.StartAsync(Review.Replace("CONTEXT", "fresh", StringComparison.Ordinal));
		string child = await fixture.StartReviewAsync();
		var first = await fixture.ReplyAsync(child, "echo: review the change");
		string runId = fixture.Session.Workflow.Current!.Id;
		fixture.Session.RestartAgent();
		await Eventually(() => fixture.Session.Workflow.Current!.Phase == WorkflowPhase.Paused);
		Assert.Contains("Resume to continue", fixture.Session.Workflow.Current!.PausedReason, StringComparison.Ordinal);
		Assert.Throws<InvalidOperationException>(() => fixture.Send(child, "input while suspended"));
		fixture.Session.SendAgentPrompt("main after restart");
		await fixture.ReplyAsync(null, "echo: main after restart");
		fixture.Session.Workflow.Resume(runId);
		await ContinuesAsync(fixture, child, Thread(first));
	}

	// The resumed visit reaches the same provider session, told it already holds the stage's earlier work.
	private static async Task ContinuesAsync(ConversationFixture fixture, string child, string thread) {
		string transcript = Path.Combine(fixture.State("conversation-acp"), $"session-transcript-{thread}.log");
		await Eventually(() => File.ReadAllText(transcript).Contains("has opened again; your earlier work on it is above", StringComparison.Ordinal));
		Assert.Equal(thread, Thread(await fixture.ReplyAsync(child, "echo: review the change")));
		Assert.DoesNotContain(fixture.Messages, message => Type(message) == "side-conversation-started" && Conversation(message) != child);
		fixture.Send(child, Completion);
		await fixture.ReplyAsync(child, "completeStage: Complete.");
		Assert.Equal(WorkflowPhase.Asking, fixture.Session.Workflow.Current!.Phase);
	}

	[Fact]
	public async Task UnloadPausesTheStageAndResumeContinuesItsConversationAfterReload() {
		await using var fixture = await ConversationFixture.StartAsync(Review.Replace("CONTEXT", "fresh", StringComparison.Ordinal));
		string child = await fixture.StartReviewAsync();
		var first = await fixture.ReplyAsync(child, "echo: review the change");
		string runId = fixture.Session.Workflow.Current!.Id;
		Assert.True((await fixture.Host.UnloadSessionAsync("conversation")).Ok);
		Assert.True((await fixture.Host.InvokeCommandAsync(fixture.Host.WorkspaceSession.SlotId, SessionCommands.LoadSession,
			new { id = fixture.Host.SlotId("conversation") }, CancellationToken.None)).Ok);
		await Eventually(() => fixture.Host.Core.SessionForTest("conversation") is not null);
		Assert.Equal((runId, WorkflowPhase.Paused), (fixture.Session.Workflow.Current!.Id, fixture.Session.Workflow.Current.Phase));
		await Eventually(() => fixture.Session.Agent.Controls!.ControlState.Ready);
		fixture.Session.Workflow.Resume(runId);
		await ContinuesAsync(fixture, child, Thread(first));
	}
}
