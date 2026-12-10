namespace Weavie.Core.Sessions;

/// <summary>
/// The state of a session's embedded Claude, derived from its hook stream + process supervisor and shown on
/// the session switcher rail. See docs/specs/multi-session-and-worktrees.md.
/// </summary>
public enum SessionStatus {
	/// <summary>Claude is launching and hasn't produced its first hook event yet.</summary>
	Starting,

	/// <summary>A turn is in progress — Claude is working (prompt submitted / tools running).</summary>
	Working,

	/// <summary>Claude needs the user: a permission prompt or an idle "waiting for input" notice.</summary>
	NeedsInput,

	/// <summary>The last turn ended; Claude is idle and waiting (calm — fades to neutral in the UI).</summary>
	Idle,

	/// <summary>
	/// The last turn ended, but the session will resume itself: it armed a self-continuation (a scheduled
	/// wakeup or a detached background task) or its workflow run owes the next turn, and that hasn't fired yet.
	/// Idle to the eye, but not done — the update drain holds for it so an auto-update never restarts away a
	/// pending overnight step. See docs/specs/runner-auto-update.md.
	/// </summary>
	Waiting,

	/// <summary>
	/// The last turn ended and nothing else is pending, but an armed script is live and can wake the agent. Shown as
	/// background work; unlike <see cref="Waiting"/> it never holds the update drain, since a script can run for days.
	/// </summary>
	Watching,

	/// <summary>Claude's process crashed or crash-looped (reported by the supervisor).</summary>
	Error,
}

/// <summary>
/// A status change: the status the session left and the one it is in now. A workflow hand-off that ends idle
/// reports the status that entered it, since the hand-off belongs to the turn before it.
/// <paramref name="ScriptArmedThisTurn"/> marks a turn that rests on <see cref="SessionStatus.Watching"/> because it
/// armed the session's first live script.
/// </summary>
public readonly record struct SessionStatusChange(SessionStatus Previous, SessionStatus Next, bool ScriptArmedThisTurn);
