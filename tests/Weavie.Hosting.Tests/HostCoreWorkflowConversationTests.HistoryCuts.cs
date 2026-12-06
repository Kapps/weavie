using Weavie.Core.Agents;
using Weavie.Workflows;
using Xunit;
using static Weavie.Hosting.Tests.HostCoreWorkflowTests;

namespace Weavie.Hosting.Tests;

// A rewind or /clear cuts the conversation, never the run: a stage in the session's conversation stays where it was, a
// stage in its own conversation loses it and pauses, and the run's rows the cut removed are recorded again after it.
public sealed partial class HostCoreWorkflowConversationTests {
	private static int RailRows(ConversationFixture fixture) => fixture.Session.Agent.Output.View("conversation-acp", null).Rows
		.Count(row => row.Type is AgentWorkflowRail.RunRow or AgentWorkflowRail.VisitRow);

	[Fact]
	public async Task RewindingPastAStageInTheSessionsConversationLeavesTheRunAndRecordsItsRowsAgain() {
		await using var fixture = await ConversationFixture.StartAsync(Review.Replace("CONTEXT", "continue", StringComparison.Ordinal));
		fixture.Session.Workflow.Start("conversation", Json("{}"));
		await fixture.ReplyAsync(null, "echo: review the change");
		await fixture.MessageAsync(message => Type(message) == "turn-completed" && Conversation(message) is null
			&& message.GetProperty("turnId").GetString() == "2");
		await Eventually(() => RailRows(fixture) == 2);

		await fixture.Session.Agent.Rewind!.RewindBeforeAsync("2");

		Assert.Equal(("review", WorkflowPhase.Open), (fixture.Session.Workflow.Current!.Stage, fixture.Session.Workflow.Current.Phase));
		await Eventually(() => RailRows(fixture) == 2);
	}

	[Fact]
	public async Task ClearingLeavesAStageInTheSessionsConversationAndRecordsTheRunsRowsAgain() {
		await using var fixture = await ConversationFixture.StartAsync(Review.Replace("CONTEXT", "continue", StringComparison.Ordinal));
		fixture.Session.Workflow.Start("conversation", Json("{}"));
		await fixture.ReplyAsync(null, "echo: review the change");
		await Eventually(() => RailRows(fixture) == 2);

		fixture.Session.StartNewAgentConversation();
		await Eventually(() => !fixture.Session.Agent.Output.View("conversation-acp", null).Rows.Any(row => row.Type == "user-message"));

		Assert.Equal(("review", WorkflowPhase.Open), (fixture.Session.Workflow.Current!.Stage, fixture.Session.Workflow.Current.Phase));
		await Eventually(() => RailRows(fixture) == 2);
	}

	[Fact]
	public async Task ClearingPausesAStageInItsOwnConversation() {
		await using var fixture = await ConversationFixture.StartAsync(Review.Replace("CONTEXT", "fresh", StringComparison.Ordinal));
		await fixture.StartReviewAsync();

		fixture.Session.StartNewAgentConversation();

		await Eventually(() => fixture.Session.Workflow.Current!.Phase == WorkflowPhase.Paused);
		Assert.Contains("lost its conversation", fixture.Session.Workflow.Current!.PausedReason, StringComparison.Ordinal);
		await Eventually(() => RailRows(fixture) == 2);
	}
}
