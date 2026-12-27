namespace Weavie.Core.Worktrees;

/// <summary>
/// Runs one repo's configured <c>worktree.setupCommand</c> / <c>worktree.teardownCommand</c> on the host's
/// <see cref="WorktreeCommandRunner"/>. Settings are read live through the injected getters, so an edit takes effect next run.
/// </summary>
public sealed class ShellWorktreeProvisioner : IWorktreeProvisioner {
	private readonly WorktreeCommandRunner _runner;
	private readonly Func<Task<string>> _setupCommand;
	private readonly Func<string> _teardownCommand;
	private readonly Func<TimeSpan> _noticeAfter;

	/// <summary>
	/// Creates a provisioner for the commands <paramref name="setupCommand"/> and <paramref name="teardownCommand"/>
	/// return, each reported as long-running after <paramref name="noticeAfter"/>.
	/// </summary>
	public ShellWorktreeProvisioner(
		WorktreeCommandRunner runner, Func<Task<string>> setupCommand, Func<string> teardownCommand, Func<TimeSpan> noticeAfter) {
		ArgumentNullException.ThrowIfNull(runner);
		ArgumentNullException.ThrowIfNull(setupCommand);
		ArgumentNullException.ThrowIfNull(teardownCommand);
		ArgumentNullException.ThrowIfNull(noticeAfter);
		_runner = runner;
		_setupCommand = setupCommand;
		_teardownCommand = teardownCommand;
		_noticeAfter = noticeAfter;
	}

	/// <inheritdoc/>
	public Task<WorktreeCommandResult> RunSetupAsync(string worktreePath) =>
		_runner.RunAsync(WorktreeCommandPhase.Setup, worktreePath, _setupCommand, _noticeAfter());

	/// <inheritdoc/>
	public Task<WorktreeCommandResult> RunTeardownAsync(string worktreePath) =>
		_runner.RunAsync(WorktreeCommandPhase.Teardown, worktreePath, () => Task.FromResult(_teardownCommand()), _noticeAfter());
}
