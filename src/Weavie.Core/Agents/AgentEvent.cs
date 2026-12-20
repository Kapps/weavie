using Weavie.Core.Processes;
using Weavie.Core.Review.Hints;

namespace Weavie.Core.Agents;

/// <summary>A provider-neutral fact observed from an agent session.</summary>
public abstract record AgentEvent;

/// <summary>An event owned by one side conversation within the agent session.</summary>
public sealed record AgentConversationEvent(string ConversationId, AgentEvent Value) : AgentEvent;

/// <summary>A side conversation no longer owns activity in the agent session.</summary>
public sealed record AgentConversationRemoved(string ConversationId) : AgentEvent;

/// <summary>The agent session started or restarted.</summary>
public sealed record AgentSessionStarted(string? Source) : AgentEvent;

/// <summary>The provider's supervised runtime process changed state.</summary>
public sealed record AgentProcessChanged(SupervisorStateChanged Change) : AgentEvent;

/// <summary>The structured agent runtime can no longer serve the session.</summary>
public sealed record AgentRuntimeFailed : AgentEvent;

/// <summary>A user prompt entered the agentic loop; <paramref name="Prompt"/> is its text when the provider reports one.</summary>
public sealed record AgentPromptSubmitted(string? SessionId, string? Prompt) : AgentEvent;

/// <summary>The agent discarded submissions it had accepted, before they became prompts.</summary>
public sealed record AgentSubmissionsDropped : AgentEvent;

/// <summary>The agent turn stopped, optionally with a pending self-resumption.</summary>
public sealed record AgentTurnStopped(bool WillResume) : AgentEvent;

/// <summary>Whether the session still runs subagents or background tasks beside its turns.</summary>
public sealed record AgentBackgroundChanged(bool Running) : AgentEvent;

/// <summary>The agent emitted a user-facing notification.</summary>
public sealed record AgentNotification(string? Message) : AgentEvent;

/// <summary>The agent is requesting permission for a tool invocation.</summary>
public sealed record AgentPermissionRequested : AgentEvent;

/// <summary>The provider resolved a permission request.</summary>
public sealed record AgentPermissionResolved(bool RequiresUserInput) : AgentEvent;

/// <summary>The agent is requesting structured user input or authentication.</summary>
public sealed record AgentInputRequested : AgentEvent;

/// <summary>The provider resolved a structured input or authentication request.</summary>
public sealed record AgentInputResolved(bool RequiresUserInput, bool WorkContinues, bool HasBackgroundWork) : AgentEvent;

/// <summary>A provider reported its current edit disposition.</summary>
public sealed record AgentEditDispositionObserved(string Disposition) : AgentEvent;

/// <summary>A normalized file mutation associated with a tool invocation.</summary>
public abstract record AgentMutation {
	private AgentMutation() { }

	/// <summary>
	/// The tool is not a recognized direct file mutation — including a shell command or tool call whose file
	/// side-effects the provider doesn't enumerate (Weavie tracks structured edits, not scanned side-effects).
	/// </summary>
	public sealed record None : AgentMutation;

	/// <summary>The tool directly mutates <paramref name="Path"/>, resolved relative to <paramref name="Cwd"/>.</summary>
	public sealed record File(string Path, string? Cwd, bool ProvidesEditLocation) : AgentMutation;

	/// <summary>The tool directly mutates multiple files.</summary>
	public sealed record Files(IReadOnlyList<File> Items) : AgentMutation;
}

/// <summary>A tool's mutation and whether another interaction still requires the user.</summary>
public abstract record AgentToolEvent(AgentMutation Mutation) : AgentEvent {
	/// <summary>Whether the provider still has an unanswered permission, input, or authentication request.</summary>
	public bool RequiresUserInput { get; init; }
}

/// <summary>A tool is about to run.</summary>
public sealed record AgentToolStarting(AgentMutation Mutation) : AgentToolEvent(Mutation);

/// <summary>A tool finished running.</summary>
public sealed record AgentToolCompleted(AgentMutation Mutation) : AgentToolEvent(Mutation);

/// <summary>The agent reported line-anchored review findings; relative paths resolve against <paramref name="Cwd"/>.</summary>
public sealed record AgentReviewFindingsReported(IReadOnlyList<ReviewFinding> Findings, string? Cwd) : AgentEvent;

/// <summary>The agent reported review findings Weavie could not read.</summary>
public sealed record AgentReviewFindingsUnreadable(string Error) : AgentEvent;

/// <summary>An event with no shared Weavie behavior.</summary>
public sealed record AgentOtherEvent : AgentEvent;

/// <summary>The first changed line, with its absolute review path and workspace-relative display path.</summary>
public sealed record AgentEditLocation(string Path, string DisplayPath, int Line) {
	/// <summary>The clickable location as displayed in a text surface.</summary>
	public string JumpLink => $"{DisplayPath}:{Line}";
}

/// <summary>Synchronous feedback produced while shared consumers observe one agent event.</summary>
public sealed record AgentEventFeedback {
	/// <summary>No feedback for the provider.</summary>
	public static AgentEventFeedback None { get; } = new() { EditLocations = [] };

	/// <summary>Locations confirmed by observing the completed file mutation.</summary>
	public required IReadOnlyList<AgentEditLocation> EditLocations { get; init; }
}
