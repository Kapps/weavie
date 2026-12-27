using Weavie.Core.FileSystem;
using Weavie.Core.Processes;

namespace Weavie.Core.Worktrees;

/// <summary>
/// Runs worktrees' setup and teardown commands through the platform shell and owns each one until it ends, so a
/// running command can always be listed and stopped. A worktree runs one at a time.
/// </summary>
public sealed class WorktreeCommandRunner : IAsyncDisposable {
	private readonly Lock _gate = new();
	private readonly Dictionary<string, WorktreeCommandRun> _running = new(PathIdentity.Comparer);
	private readonly TimeProvider _time;
	private bool _disposed;

	/// <summary>Creates a runner that measures how long commands take on <paramref name="time"/>.</summary>
	public WorktreeCommandRunner(TimeProvider time) {
		ArgumentNullException.ThrowIfNull(time);
		_time = time;
	}

	/// <summary>Raised just before a command starts.</summary>
	public event Action<WorktreeCommandRun>? Starting;

	/// <summary>Raised once for a run that outlasts its notice time; the run may end while this is being handled.</summary>
	public event Action<WorktreeCommandRun>? RunningLong;

	/// <summary>Raised when a command that started has ended, once it is no longer <see cref="Running"/>.</summary>
	public event Action<WorktreeCommandRun, WorktreeCommandResult>? Finished;

	/// <summary>The runs that have not ended.</summary>
	public IReadOnlyList<WorktreeCommandRun> Running {
		get {
			lock (_gate) return [.. _running.Values];
		}
	}

	/// <summary>The run in <paramref name="worktreePath"/>, or null when nothing runs there.</summary>
	public WorktreeCommandRun? Find(string worktreePath) {
		lock (_gate) return _running.GetValueOrDefault(PathIdentity.Normalize(worktreePath));
	}

	/// <summary>
	/// Runs the command <paramref name="command"/> resolves to in <paramref name="worktreePath"/>; nothing when it is
	/// blank. The run is listed from this call on, and reported once it has taken <paramref name="noticeAfter"/>.
	/// </summary>
	public Task<WorktreeCommandResult> RunAsync(
		WorktreeCommandPhase phase, string worktreePath, Func<Task<string>> command, TimeSpan noticeAfter) {
		ArgumentException.ThrowIfNullOrEmpty(worktreePath);
		ArgumentNullException.ThrowIfNull(command);
		var run = new WorktreeCommandRun(phase, PathIdentity.Normalize(worktreePath), _time);
		lock (_gate) {
			if (_disposed) {
				return Task.FromResult(new WorktreeCommandResult { Ran = false, Stopped = true });
			}

			if (!_running.TryAdd(run.WorktreePath, run)) {
				throw new InvalidOperationException($"A setup or teardown command is already running in '{worktreePath}'.");
			}

			return run.Completion = Task.Run(() => RunToEndAsync(run, command, noticeAfter));
		}
	}

	/// <summary>Stops every run and refuses new ones.</summary>
	public async ValueTask DisposeAsync() {
		WorktreeCommandRun[] running;
		lock (_gate) {
			_disposed = true;
			running = [.. _running.Values];
		}

		await Task.WhenAll(running.Select(run => run.StopAsync())).ConfigureAwait(false);
	}

	private async Task<WorktreeCommandResult> RunToEndAsync(WorktreeCommandRun run, Func<Task<string>> command, TimeSpan noticeAfter) {
		WorktreeCommandResult result;
		try {
			result = await ExecuteAsync(run, command, noticeAfter).ConfigureAwait(false);
		} finally {
			lock (_gate) _running.Remove(run.WorktreePath);
		}

		if (result.Ran) {
			Finished?.Invoke(run, result);
		}

		return result;
	}

	private async Task<WorktreeCommandResult> ExecuteAsync(WorktreeCommandRun run, Func<Task<string>> command, TimeSpan noticeAfter) {
		try {
			run.Command = (await command().WaitAsync(run.Stopping).ConfigureAwait(false)).Trim();
			if (run.Command.Length == 0) {
				return new WorktreeCommandResult { Ran = false };
			}

			Starting?.Invoke(run);
			using var notice = _time.CreateTimer(_ => {
				run.IsLong = true;
				RunningLong?.Invoke(run);
			}, null, noticeAfter, Timeout.InfiniteTimeSpan);
			var exit = await ProcessCapture.RunAsync(SetupShell.Request(run.Command, run.WorktreePath), run, run.Stopping).ConfigureAwait(false);
			// A shell that couldn't start is a failed run, not a throw, so teardown can't block removal.
			return new WorktreeCommandResult {
				Ran = true,
				ExitCode = exit.ExitCode,
				Output = exit.StartFailure is { } failure ? $"Unable to start the shell to run the command: {failure.Message}" : run.Output,
			};
		} catch (OperationCanceledException) when (run.Stopping.IsCancellationRequested) {
			return new WorktreeCommandResult { Ran = run.Command.Length > 0, Stopped = true, Output = run.Output };
		}
	}
}
