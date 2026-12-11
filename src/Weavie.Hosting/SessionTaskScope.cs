using Weavie.Core.Usage;

namespace Weavie.Hosting;

internal sealed class SessionTaskScope : IAsyncDisposable {
	private readonly object _gate = new();
	private readonly HashSet<Task> _tasks = [];
	private readonly CancellationTokenSource _stopping = new();
	private readonly Action<string> _log;
	private readonly Func<ModelDispatch> _caller;
	private readonly TaskCompletionSource _stopped =
		new(TaskCreationOptions.RunContinuationsAsynchronously);
	private bool _closed;

	public SessionTaskScope(Action<string> log) : this(log, static () => ModelDispatch.Caller) { }

	public SessionTaskScope(Action<string> log, IModelAccount account)
		: this(log, () => {
			var caller = ModelDispatch.Caller;
			return ReferenceEquals(caller.Account, account) ? caller : new(account, UsageOwner.Outside, "Session work");
		}) { }

	private SessionTaskScope(Action<string> log, Func<ModelDispatch> caller) {
		ArgumentNullException.ThrowIfNull(log);
		_log = log;
		_caller = caller;
		Stopping = _stopping.Token;
	}

	public CancellationToken Stopping { get; }

	public Task Run(Func<CancellationToken, Task> work) {
		ArgumentNullException.ThrowIfNull(work);
		var admitted = new TaskCompletionSource();
		Task task;
		lock (_gate) {
			if (_closed) {
				return Task.CompletedTask;
			}

			task = RunCoreAsync(work, admitted.Task);
			_tasks.Add(task);
		}

		_ = task.ContinueWith(
			(_, state) => {
				var scope = (SessionTaskScope)state!;
				lock (scope._gate) {
					scope._tasks.Remove(task);
				}
			},
			this,
			CancellationToken.None,
			TaskContinuationOptions.ExecuteSynchronously,
			TaskScheduler.Default);
		admitted.SetResult();
		return task;
	}

	public ValueTask DisposeAsync() {
		Task[]? tasks = null;
		lock (_gate) {
			if (!_closed) {
				_closed = true;
				tasks = [.. _tasks];
			}
		}

		if (tasks is not null) {
			_ = StopAsync(tasks);
		}

		return new ValueTask(_stopped.Task);
	}

	private async Task RunCoreAsync(Func<CancellationToken, Task> work, Task admitted) {
		try {
			await admitted.ConfigureAwait(false);
			using var scope = _caller().Enter();
			await work(_stopping.Token).ConfigureAwait(false);
		} catch (OperationCanceledException) when (_stopping.IsCancellationRequested) {
		} catch (Exception ex) {
			_log($"session background work failed: {ex}");
		}
	}

	private async Task StopAsync(Task[] tasks) {
		try {
			_stopping.Cancel();
			await Task.WhenAll(tasks).ConfigureAwait(false);
			_stopped.TrySetResult();
		} catch (Exception ex) {
			_stopped.TrySetException(ex);
		} finally {
			_stopping.Dispose();
		}
	}
}
