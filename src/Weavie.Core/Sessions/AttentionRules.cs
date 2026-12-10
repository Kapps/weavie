namespace Weavie.Core.Sessions;

/// <summary>An attention-worthy session event, presented to the user as a sound and/or OS notification.</summary>
public enum AttentionKind {
	/// <summary>A turn finished; the agent is idle awaiting the user.</summary>
	TurnComplete,

	/// <summary>The agent is blocked on the user: a permission prompt or a waiting-for-input notice.</summary>
	NeedsInput,

	/// <summary>The agent's process crashed or crash-looped.</summary>
	Failed,
}

/// <summary>
/// Classifies <see cref="SessionStatus"/> transitions into attention events. Booting to Idle and settling
/// to Waiting (the session resumes itself) are deliberately not events; a turn that rests on a workflow
/// hand-off completes when the run stops for the user. See docs/specs/session-attention.md.
/// </summary>
public static class AttentionRules {
	/// <summary>The attention event for <paramref name="change"/>, or <c>null</c> when it warrants none.</summary>
	public static AttentionKind? Classify(SessionStatusChange change) => change.Next switch {
		SessionStatus.Idle when change.Previous == SessionStatus.Working => AttentionKind.TurnComplete,
		SessionStatus.Watching when change.EndsHandOff && change.Previous == SessionStatus.Working => AttentionKind.TurnComplete,
		SessionStatus.NeedsInput => AttentionKind.NeedsInput,
		SessionStatus.Error => AttentionKind.Failed,
		_ => null,
	};

	// Exhaustive on purpose (like StatusName): a new kind must be wired here, not fall through silently.
	/// <summary>The wire name for <paramref name="kind"/>: the <c>session-attention</c> kind and the prefs gates key.</summary>
	public static string WireName(AttentionKind kind) => kind switch {
		AttentionKind.TurnComplete => "turnComplete",
		AttentionKind.NeedsInput => "needsInput",
		AttentionKind.Failed => "failed",
		_ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "unhandled attention kind"),
	};

	/// <summary>Parses an attention kind's wire name.</summary>
	public static AttentionKind FromWireName(string name) => name switch {
		"turnComplete" => AttentionKind.TurnComplete,
		"needsInput" => AttentionKind.NeedsInput,
		"failed" => AttentionKind.Failed,
		_ => throw new ArgumentException($"Unknown attention kind '{name}'.", nameof(name)),
	};

	/// <summary>The user-facing notification body for <paramref name="kind"/>.</summary>
	public static string NotificationBody(AttentionKind kind) => kind switch {
		AttentionKind.TurnComplete => "Turn complete — waiting on you.",
		AttentionKind.NeedsInput => "Needs your input.",
		AttentionKind.Failed => "The agent crashed.",
		_ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "unhandled attention kind"),
	};
}
