namespace Weavie.Core.Worktrees;

/// <summary>Which point in a worktree's lifecycle a command runs at.</summary>
public enum WorktreeCommandPhase {
	/// <summary>Right after <c>git worktree add</c> — the user's <c>worktree.setupCommand</c>.</summary>
	Setup,

	/// <summary>Right before <c>git worktree remove</c> — the user's <c>worktree.teardownCommand</c>.</summary>
	Teardown,
}

/// <summary>The outcome of running a worktree lifecycle command; <see cref="Ran"/> is false (a succeeded no-op) when none was configured.</summary>
public sealed record WorktreeCommandResult {
	/// <summary>Whether a command was configured and actually executed.</summary>
	public required bool Ran { get; init; }

	/// <summary>The process exit code (0 = success); meaningless when <see cref="Ran"/> is false.</summary>
	public int ExitCode { get; init; }

	/// <summary>Whether the run was stopped before the command ended by itself.</summary>
	public bool Stopped { get; init; }

	/// <summary>Everything the command printed, on either stream.</summary>
	public string Output { get; init; } = "";

	/// <summary>A no-op (nothing configured) or a zero-exit run.</summary>
	public bool Succeeded => !Stopped && (!Ran || ExitCode == 0);
}

/// <summary>
/// Runs the user-configured setup (after create) and teardown (before remove) shell commands around a
/// worktree's lifecycle. Implementations are one-shot helpers exempt from <c>ProcessSupervisor</c> and surface output rather than swallowing it.
/// </summary>
public interface IWorktreeProvisioner {
	/// <summary>Runs the configured setup command in <paramref name="worktreePath"/>; a no-op when none is set.</summary>
	Task<WorktreeCommandResult> RunSetupAsync(string worktreePath);

	/// <summary>Runs the configured teardown command in <paramref name="worktreePath"/>; a no-op when none is set.</summary>
	Task<WorktreeCommandResult> RunTeardownAsync(string worktreePath);
}
