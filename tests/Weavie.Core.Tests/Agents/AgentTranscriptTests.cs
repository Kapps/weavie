using Weavie.Core.Agents;
using Xunit;

namespace Weavie.Core.Tests;

public sealed class AgentTranscriptTests {
	[Fact]
	public void FoldsTheScopedJournalWithoutDiscardingNestedConversations() {
		var entries = AgentTranscript.FromPaneJournal([
			Message("turn-started", null, null),
			Message("user-message", "prompt-1", null) with { Text = "Fix it" },
			Message("thought-message-delta", "thought:1", "thought") with { Text = "hmm" },
			Message("item-started", "tool:1", "tool") with { Summary = "grep foo", Status = "inProgress" },
			Message("item-completed", "tool:1", "tool") with { Summary = "grep foo", Status = "completed" },
			Message("agent-message-delta", "agentMessage:1", "agentMessage") with { Text = "Fixed " },
			Message("agent-message-delta", "agentMessage:1", "agentMessage") with { Text = "it." },
			Message("user-steer", "prompt-2", null) with { Text = "Also test", Origin = new AgentTurnOrigin.Session("feat/other", "Other") },
			Message("agent-message-delta", "agentMessage:2", "agentMessage") with { Text = "side", ConversationId = "side-1" },
			Message("error", null, null) with { Text = "Agent crashed" },
			Message("turn-completed", null, null),
		], []);

		Assert.Equal([
			new(AgentTranscriptRole.User, "Fix it", null, null),
			new(AgentTranscriptRole.Tool, "grep foo", "completed", null),
			new(AgentTranscriptRole.Agent, "Fixed it.", null, null),
			new(AgentTranscriptRole.User, "Also test", null, new AgentTurnOrigin.Session("feat/other", "Other")),
			new(AgentTranscriptRole.Agent, "side", null, null),
			new AgentTranscriptEntry(AgentTranscriptRole.Error, "Agent crashed", null, null),
		], entries);
	}

	[Fact]
	public void ACompletedReplyReplacesItsStream() {
		var entries = AgentTranscript.FromPaneJournal([
			Message("agent-message-delta", "agentMessage:1", "agentMessage") with { Text = "Draf" },
			Message("item-completed", "agentMessage:1", "agentMessage") with { Text = "Final", Status = "completed" },
		], []);

		Assert.Equal([new AgentTranscriptEntry(AgentTranscriptRole.Agent, "Final", "completed", null)], entries);
	}

	[Fact]
	public void AFindingReadsAsTheAgentsWords_WithItsSayPointsAndCallPath_FromItsLatestState_ThenWhatChanged_AndAChartIsOmitted() {
		static AgentPaneMessage Block(string id, string kind) =>
			Message("item-completed", "tool:" + id, "block") with { BlockId = id, Category = kind, Summary = "First title" };
		var entries = AgentTranscript.FromPaneJournal([
			Block("cause", "finding"), Block("bare", "finding"), Block("p95", "chart"),
			Message("item-completed", "tool:again", AgentBlockReferences.FindingUpdate) with { BlockId = "cause", Text = "It was early before." },
		], [
			new("codex", null, new() {
				Id = "cause",
				Title = "It runs too late.",
				Finding = new() {
					Say = "It starts before the file is read.",
					Points = [
						new() { Head = "Order", Text = "Start runs first.", Where = "a.cs:3", Mark = "fix", Points = [new() { Head = "Why", Text = "No wait." }] },
						new() { Head = "Scope", Text = "Only on boot." },
					],
					Detail = "See `a.cs:3`.",
					Path = new() {
						Title = "Startup",
						Frames = [
							new() { Path = "a.cs", Line = 3, Token = "Start", Text = "It starts." },
							new() { Path = "b.cs", Line = 9, Token = "Wait", Text = "It waits.", Flag = "waits here" },
						],
					},
				},
			}),
			new("codex", null, new() { Id = "bare", Title = "No detail.", Finding = new() }),
			new("codex", null, new() { Id = "p95", Title = "p95", Chart = new() { Kind = "line", X = new() { Type = "number" }, Series = [] } }),
		]);

		Assert.Equal([
			new(AgentTranscriptRole.Agent,
				"It runs too late.\n\nIt starts before the file is read.\n\n- Order: Start runs first. (a.cs:3) [fix]\n  - Why: No wait.\n- Scope: Only on boot.\n\nStartup\n1. a.cs:3 Start: It starts.\n2. b.cs:9 Wait: It waits. (waits here)\n\nSee `a.cs:3`.", null, null),
			new AgentTranscriptEntry(AgentTranscriptRole.Agent, "No detail.", null, null),
			new AgentTranscriptEntry(AgentTranscriptRole.Agent, "Finding 'cause' updated: It was early before.", null, null),
		], entries);
	}

	private static AgentPaneMessage Message(string type, string? itemId, string? itemType) => new() {
		Type = type,
		ProviderId = "codex",
		ThreadId = "thread",
		TurnId = "1",
		ItemId = itemId,
		ItemType = itemType,
	};
}
