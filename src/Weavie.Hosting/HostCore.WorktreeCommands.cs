using System.Text.Json;
using Weavie.Core.Commands;
using Weavie.Core.Configuration;
using Weavie.Core.Sessions;
using Weavie.Core.Worktrees;
using Weavie.Hosting.Messaging;

namespace Weavie.Hosting;

// A worktree's setup and teardown commands run in the background and can hang, so their runner owns each one: it is
// stopped with its session and with Weavie, holds an update, and is offered to the user to stop once it runs long.
// Its notices share one key and are sent as things happen, never through the UI thread, which can outlast the host.
public sealed partial class HostCore {
	private readonly WorktreeCommandRunner _worktreeCommands;

	// Held to send a run's "still running" or its end, so the first never follows the second.
	private readonly Lock _worktreeNotices = new();

	private void ObserveWorktreeCommands() {
		_worktreeCommands.Starting += OnWorktreeCommandStarting;
		_worktreeCommands.RunningLong += NotifyRunningLong;
		_worktreeCommands.Finished += OnWorktreeCommandFinished;
	}

	private ShellWorktreeProvisioner NewWorktreeProvisioner(string root, Task configured) => new(
		_worktreeCommands,
		async () => {
			// Auto-config may be about to write the command.
			await configured.ConfigureAwait(false);
			return _settings.RequireString(CoreSettings.WorktreeSetupCommand, root);
		},
		() => _settings.RequireString(CoreSettings.WorktreeTeardownCommand, root),
		() => TimeSpan.FromMinutes(_settings.RequireInt(CoreSettings.WorktreeCommandNoticeMinutes, root)));

	/// <summary>Runs the repo's setup command in the background; the run outlives the command that asked for it.</summary>
	private void StartWorktreeSetup(Repo repo, string worktreePath) => _ = ReportSetupFailureAsync(repo.Provisioner.RunSetupAsync(worktreePath), worktreePath);

	private async Task ReportSetupFailureAsync(Task setup, string worktreePath) {
		try {
			await setup.ConfigureAwait(false);
		} catch (Exception ex) {
			Console.WriteLine($"[weavie] worktree setup command failed to run: {ex}");
			Notify("warn", $"Worktree setup for '{WorktreeLabel(worktreePath)}' couldn't run: {ex.Message}");
		}
	}

	/// <summary>Stops what runs in the worktree of a session that is closing, and takes down its notice, whose Retry needs the session.</summary>
	private async Task EndWorktreeCommandAsync(string worktreePath) {
		if (_worktreeCommands.Find(worktreePath) is { } run) {
			await run.StopAsync().ConfigureAwait(false);
		}

		ClearNotify(WorktreeCommandKey(worktreePath));
	}

	/// <summary>Stops the setup or teardown command running in a session's worktree. It takes no lifecycle gate: a delete holds that while its teardown runs.</summary>
	private async Task<CommandResult> StopSetupAsync(string? sessionId) {
		if (sessionId is null || _sessions?.Find(sessionId) is not { } slot) {
			return CommandResult.Failure(NoSuchSession(sessionId));
		}

		if (_worktreeCommands.Find(slot.WorktreePath) is not { } run || !await run.StopAsync().ConfigureAwait(false)) {
			return CommandResult.Failure($"No setup command is running in '{NameOf(slot)}'.");
		}

		if (run.Phase == WorktreeCommandPhase.Setup) {
			NotifySetupEnded(run.WorktreePath, $"Setup of worktree '{WorktreeLabel(run.WorktreePath)}' was stopped.");
		}

		return CommandResult.Success();
	}

	private Task<CommandResult> RunSetupAsync(string? sessionId, CancellationToken ct) =>
		RunSlotLifecycleAsync(sessionId, NoSuchSession(sessionId), slot => {
			if (KeepsFolder(slot)) {
				return Task.FromResult(CommandResult.Failure($"'{NameOf(slot)}' is on the repository's own folder, and setup runs only in a worktree."));
			}

			if (string.IsNullOrWhiteSpace(_settings.RequireString(CoreSettings.WorktreeSetupCommand, slot.Repo.Root))) {
				return Task.FromResult(CommandResult.Failure($"'{slot.Repo.Label}' has no setup command; set {CoreSettings.WorktreeSetupCommand} first."));
			}

			if (_worktreeCommands.Find(slot.WorktreePath) is not null) {
				return Task.FromResult(CommandResult.Failure($"Setup is already running in '{NameOf(slot)}'."));
			}

			StartWorktreeSetup(slot.Repo, slot.WorktreePath);
			return Task.FromResult(CommandResult.Success());
		}, ct);

	private void OnWorktreeCommandStarting(WorktreeCommandRun run) {
		string label = WorktreeLabel(run.WorktreePath);
		string message = run.Phase == WorktreeCommandPhase.Setup
			? $"Setting up worktree '{label}'… ({run.Command})"
			: $"Cleaning up worktree '{label}'… ({run.Command})";
		Notify("info", message, WorktreeCommandKey(run.WorktreePath));
	}

	/// <summary>Tells a page that just connected about every command that is running long.</summary>
	private void SurfaceLongWorktreeCommands() {
		foreach (var run in _worktreeCommands.Running.Where(run => run.IsLong)) {
			NotifyRunningLong(run);
		}
	}

	private void NotifyRunningLong(WorktreeCommandRun run) {
		string what = run.Phase == WorktreeCommandPhase.Setup ? "Setup" : "Cleanup";
		int minutes = (int)run.Elapsed.TotalMinutes;
		string printed = run.LastLine is { Length: > 0 } line ? $"Last output: {line}" : "It has printed nothing.";
		lock (_worktreeNotices) {
			if (ReferenceEquals(_worktreeCommands.Find(run.WorktreePath), run)) {
				Notify(
					"warn",
					$"{what} of worktree '{WorktreeLabel(run.WorktreePath)}' is still running after {minutes} minute{(minutes == 1 ? "" : "s")} ({run.Command}). {printed}",
					WorktreeCommandKey(run.WorktreePath), "Stop", SessionCommands.StopSetup, WorktreeSessionArgs(run.WorktreePath));
			}
		}
	}

	private void OnWorktreeCommandFinished(WorktreeCommandRun run, WorktreeCommandResult result) {
		string phase = run.Phase == WorktreeCommandPhase.Setup ? "setup" : "teardown";
		string label = WorktreeLabel(run.WorktreePath);
		string outcome = result.Stopped ? "stopped" : $"exit {result.ExitCode}";
		if (!string.IsNullOrWhiteSpace(result.Output)) {
			Console.WriteLine($"[worktree-{phase}] {run.Command} ({outcome}) in {run.WorktreePath}{Environment.NewLine}{result.Output}");
		}

		string key = WorktreeCommandKey(run.WorktreePath);
		lock (_worktreeNotices) {
			if (result.Stopped) {
				ClearNotify(key);
			} else if (result.Succeeded) {
				Notify("info", run.Phase == WorktreeCommandPhase.Setup
					? $"Worktree '{label}' is ready."
					: $"Worktree '{label}' cleaned up.", key);
			} else if (run.Phase == WorktreeCommandPhase.Setup) {
				NotifySetupEnded(run.WorktreePath, $"Setup of worktree '{label}' failed ({outcome}) — see console.");
			} else {
				Notify("warn", $"Cleanup of worktree '{label}' failed ({outcome}) — see console.", key);
			}
		}
	}

	private void NotifySetupEnded(string worktreePath, string message) => Notify(
		"warn", message, WorktreeCommandKey(worktreePath), "Retry", SessionCommands.RunSetup, WorktreeSessionArgs(worktreePath));

	private static string WorktreeCommandKey(string worktreePath) => $"worktree-command:{SessionSlot.IdFor(worktreePath)}";

	private static string WorktreeSessionArgs(string worktreePath) =>
		JsonSerializer.Serialize(new SessionSlotArgs(SessionSlot.IdFor(worktreePath)), WireJson.Default.SessionSlotArgs);

	internal IReadOnlyList<WorktreeCommandRun> RunningWorktreeCommandsForTest => _worktreeCommands.Running;

	private static string WorktreeLabel(string path) =>
		Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
}
