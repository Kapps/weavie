using System.Text.Json.Serialization;

namespace Weavie.Workflows;

/// <summary>What a visit is a pass through.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<WorkflowVisitKind>))]
public enum WorkflowVisitKind {
	/// <summary>A stage with work: one agent turn and its revisions.</summary>
	Work,

	/// <summary>A stage with stages; its children are their visits.</summary>
	Group,

	/// <summary>A <c>foreach</c> stage; its children are its tasks.</summary>
	List,

	/// <summary>One entry of a <c>foreach</c> stage.</summary>
	Task,
}

/// <summary>Where a visit is.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<WorkflowVisitState>))]
public enum WorkflowVisitState {
	/// <summary>The model is answering its <c>if</c> or <c>then</c>.</summary>
	Deciding,

	/// <summary>The agent is working.</summary>
	Running,

	/// <summary>Its decision waits for the user.</summary>
	Asking,

	/// <summary>The run paused in it; see <see cref="WorkflowVisit.Reason"/>.</summary>
	Paused,

	/// <summary>It finished.</summary>
	Done,

	/// <summary>Its <c>if</c> said no.</summary>
	Skipped,

	/// <summary>The user jumped elsewhere while it was open.</summary>
	Left,

	/// <summary>The run was cancelled while it was open.</summary>
	Cancelled,
}

/// <summary>One pass of a run through a stage, group, task list or task, in the order the run made them.</summary>
public sealed record WorkflowVisit {
	/// <summary>The visit's number in its run, from 1.</summary>
	public required int Id { get; init; }

	/// <summary>The group, list or task visit holding it, or 0 at the top level.</summary>
	public required int Parent { get; init; }

	/// <summary>The stage visited.</summary>
	public required string Stage { get; init; }

	/// <summary>What the visit is a pass through.</summary>
	public required WorkflowVisitKind Kind { get; init; }

	/// <summary>The task's 1-based index in its list, or 0 when the visit is no task.</summary>
	public required int Task { get; init; }

	/// <summary>The task's item text, or empty when the visit is no task.</summary>
	public required string Item { get; init; }

	/// <summary>Which visit of <see cref="Stage"/> under <see cref="Parent"/> this is, from 1.</summary>
	public required int Pass { get; init; }

	/// <summary>Where the visit is.</summary>
	public required WorkflowVisitState State { get; init; }

	/// <summary>The summary the agent gave when it completed the stage, or empty.</summary>
	public required string Summary { get; init; }

	/// <summary>Why the run paused in it, who said no to it when its <c>if</c> skipped it, or empty.</summary>
	public required string Reason { get; init; }

	/// <summary>The role the stage ran under, or <see langword="null"/> for the session's own agent.</summary>
	public required string? Role { get; init; }

	/// <summary>How the stage obtained its conversation.</summary>
	public required WorkflowContext Context { get; init; }

	/// <summary>Whether the stage worked in a conversation other than the session's own.</summary>
	public required bool OwnConversation { get; init; }

	/// <summary>When the visit started.</summary>
	public required DateTimeOffset Started { get; init; }

	/// <summary>When the visit ended, or <see langword="null"/> while it is open.</summary>
	public required DateTimeOffset? Ended { get; init; }

	/// <summary>Completions of the stage that were rejected in this visit.</summary>
	public required int Attempts { get; init; }
}
