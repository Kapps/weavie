namespace Weavie.Core.Agents;

/// <summary>
/// A workflow run's title row in the session's conversation: its <paramref name="State"/> (running, needsYou, paused, done,
/// or cancelled), its span in Unix milliseconds, and the prompt and image paths its session was created with.
/// </summary>
public sealed record AgentWorkflowRunRow(
	string Id, string Workflow, string State, long StartedAtMs, long? EndedAtMs, string Prompt, IReadOnlyList<string> Images) {
	/// <summary>Whether <paramref name="other"/> says the same, images compared by value.</summary>
	public bool Same(AgentWorkflowRunRow? other) =>
		other is not null && this with { Images = [] } == other with { Images = [] } && Images.SequenceEqual(other.Images);
}

/// <summary>
/// One visit of run <paramref name="Run"/>, as its row in the session's conversation shows it. <paramref name="Kind"/> is
/// work, group, list, or task; <paramref name="State"/> deciding, running, asking, paused, done, skipped, left, or cancelled;
/// <paramref name="Summary"/> its outcome, a group's or task list's being its latest child's.
/// </summary>
public sealed record AgentWorkflowVisitRow(
	string Run, int Id, int Parent, string Stage, string Kind, int Task, string Item, int Pass, string State,
	string Summary, string Reason, string? Role, bool OwnConversation, long StartedAtMs, long? EndedAtMs, int Attempts);
