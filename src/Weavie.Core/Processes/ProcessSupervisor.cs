using Weavie.Core.Diagnostics;

namespace Weavie.Core.Processes;

/// <summary>
/// Supervises a single long-lived child: launches it via a caller-supplied <c>start</c> delegate, watches for
/// exit, and relaunches it per a <see cref="RestartPolicy"/> with exponential backoff and a crash-loop breaker.
/// Process-agnostic — a PTY terminal, a <see cref="System.Diagnostics.Process"/>, or anything else is supervised
/// the same way.
/// <para>Thread-safe. <see cref="SupervisedLaunch.NotifyExited"/> may be called from any thread; an exit
/// arriving while not <see cref="SupervisorState.Running"/> is ignored, as is any exit reported for an instance
/// that is no longer the current one (so a stopped predecessor's late exit never restarts its healthy replacement).
/// <see cref="StateChanged"/> handlers run in transition order on a separate observer lane.</para>
/// </summary>
public sealed class ProcessSupervisor : IDisposable {
	private readonly Action<SupervisedLaunch> _start;
	private readonly Action _stop;
	private readonly SupervisionOptions _options;
	private readonly Action<SupervisorLogEntry>? _log;
	private readonly DiagnosticWorker? _logDiagnostics;
	private readonly ISupervisorClock _clock;
	private readonly object _gate = new();
	private readonly object _stopGate = new();
	private readonly Queue<DateTimeOffset> _recentRestarts = new();
	private readonly Queue<StateNotification> _notifications = [];
	private TaskCompletionSource _notificationIdle = CompletedNotification();

	private SupervisorState _state = SupervisorState.Idle;
	private int _attempt;              // launches so far (0 = first launch in flight, grows on restart)
	private SupervisedLaunch? _current; // the live instance's handle; exits from any other handle are stale
	private int _restartCount;         // launches beyond the first
	private long _generation;         // every launch, including an intentional stop/start, gets a new identity
	private int _consecutiveCrashes;   // drives backoff growth; reset by a healthy run
	private DateTimeOffset _startedAt;
	private CancellationTokenSource? _cts;
	private bool _disposed;
	private int _notificationsClosed;
	private bool _notificationRunning;

	/// <summary>Creates a supervisor. Nothing launches until <see cref="Start"/> is called.</summary>
	/// <param name="name">A short name for logging and status (e.g. <c>"terminal:claude"</c>).</param>
	/// <param name="start">
	/// Launches a fresh instance and wires its exit to the handle's <see cref="SupervisedLaunch.NotifyExited"/>.
	/// An exception thrown here is treated as a crash and feeds the backoff/breaker.
	/// </param>
	/// <param name="stop">
	/// Kills/disposes the current instance; must be a safe no-op when nothing is running.
	/// </param>
	/// <param name="options">Restart policy and backoff/crash-loop tunables.</param>
	/// <param name="log">Optional sink for structured lifecycle logging.</param>
	/// <param name="clock">Clock for delays and timing; defaults to <see cref="SystemSupervisorClock"/>.</param>
	public ProcessSupervisor(
		string name,
		Action<SupervisedLaunch> start,
		Action stop,
		SupervisionOptions options,
		Action<SupervisorLogEntry>? log,
		ISupervisorClock? clock) {
		ArgumentException.ThrowIfNullOrEmpty(name);
		ArgumentNullException.ThrowIfNull(start);
		ArgumentNullException.ThrowIfNull(stop);
		ArgumentNullException.ThrowIfNull(options);
		if (options.BackoffMultiplier < 1.0) {
			throw new ArgumentOutOfRangeException(nameof(options), "BackoffMultiplier must be >= 1.");
		}

		if (options.MaxRestartsInWindow < 0) {
			throw new ArgumentOutOfRangeException(nameof(options), "MaxRestartsInWindow must be >= 0.");
		}

		if (options.MaxConsecutiveFailures < 0) {
			throw new ArgumentOutOfRangeException(nameof(options), "MaxConsecutiveFailures must be >= 0.");
		}

		Name = name;
		_start = start;
		_stop = stop;
		_options = options;
		_log = log;
		_clock = clock ?? new SystemSupervisorClock();
		_logDiagnostics = log is null
			? null
			: new DiagnosticWorker(message => log(new SupervisorLogEntry(Name, SupervisorLogLevel.Error, message)));
	}

	/// <summary>The supervised process's name.</summary>
	public string Name { get; }

	/// <summary>A snapshot of the current lifecycle state (it can change immediately after you read it).</summary>
	public SupervisorState State {
		get {
			lock (_gate) {
				return _state;
			}
		}
	}

	/// <summary>Total restarts performed since construction.</summary>
	public int RestartCount {
		get {
			lock (_gate) {
				return _restartCount;
			}
		}
	}

	/// <summary>Monotonic identity of the current/most-recent launched generation; zero before the first launch.</summary>
	public long Generation {
		get {
			lock (_gate) {
				return _generation;
			}
		}
	}

	/// <summary>Raised in transition order on an observer lane that cannot block process supervision.</summary>
	public event Action<SupervisorStateChanged>? StateChanged;

	/// <summary>
	/// Launches the process (attempt 0). No-op if it is already running or scheduled to restart, or if the
	/// supervisor has been disposed.
	/// </summary>
	public void Start() {
		SupervisedLaunch launch;
		lock (_gate) {
			if (_disposed || _state is SupervisorState.Running or SupervisorState.BackingOff) {
				return;
			}

			_cts?.Dispose();
			_cts = new CancellationTokenSource();
			_state = SupervisorState.Running;
			_attempt = 0;
			_startedAt = _clock.UtcNow;
			// The handle becomes current in the same lock hold that flips to Running, so a predecessor's late
			// exit can never slip through the Running check while still matching _current.
			_generation++;
			launch = new SupervisedLaunch(this, 0, _generation);
			_current = launch;
			QueueStateChangedLocked(new SupervisorStateChanged(SupervisorState.Running, null, _restartCount));
		}

		Log(SupervisorLogLevel.Info, "starting");
		Launch(launch);
	}

	internal void NotifyLaunchExited(SupervisedLaunch launch, int exitCode) =>
		OnInstanceEnded(launch, exitCode, stopCurrent: false);

	/// <summary>
	/// Replaces a running instance that is alive but no longer healthy. The replacement is recorded as a failed
	/// generation, so it follows the same backoff and crash-loop breaker as a non-zero process exit.
	/// </summary>
	/// <returns><c>true</c> when the current running generation was reported; otherwise <c>false</c>.</returns>
	public bool ReportUnhealthy(long generation, string reason) {
		ArgumentOutOfRangeException.ThrowIfNegativeOrZero(generation);
		ArgumentException.ThrowIfNullOrEmpty(reason);
		SupervisedLaunch launch;
		lock (_gate) {
			if (_disposed
				|| _state != SupervisorState.Running
				|| _generation != generation
				|| _current is null) {
				return false;
			}

			launch = _current;
		}

		bool reported = OnInstanceEnded(launch, exitCode: -1, stopCurrent: true);
		if (reported) {
			Log(SupervisorLogLevel.Error, $"unhealthy generation: {reason}");
		}

		return reported;
	}

	/// <summary>
	/// Records that the current generation has stayed responsive through its configured healthy window.
	/// Returns <c>false</c> for a stale, stopped, or still-probationary generation.
	/// </summary>
	public bool ReportHealthy(long generation) {
		ArgumentOutOfRangeException.ThrowIfNegativeOrZero(generation);
		lock (_gate) {
			if (_disposed
				|| _state != SupervisorState.Running
				|| _generation != generation
				|| _clock.UtcNow - _startedAt < _options.HealthyAfter) {
				return false;
			}

			_consecutiveCrashes = 0;
			return true;
		}
	}

	/// <summary>
	/// Stops the process and cancels any pending restart; the resulting exit is treated as intentional and is
	/// not relaunched. No-op if already idle or disposed. Safe to call repeatedly.
	/// </summary>
	public void Stop() {
		lock (_gate) {
			if (_disposed || _state == SupervisorState.Idle) {
				return;
			}

			_cts?.Cancel();
			_state = SupervisorState.Idle;
			_current = null; // the instance being stopped is no longer anyone's current — its exit is stale
			_consecutiveCrashes = 0;
			_recentRestarts.Clear();
			QueueStateChangedLocked(new SupervisorStateChanged(SupervisorState.Idle, null, _restartCount));
		}

		Log(SupervisorLogLevel.Info, "stopping");
		SafeStop();
	}

	/// <summary>Stops the process (no relaunch) and releases resources. Idempotent.</summary>
	public void Dispose() {
		lock (_gate) {
			if (_disposed) {
				return;
			}

			_disposed = true;
			Volatile.Write(ref _notificationsClosed, 1);
			_notifications.Clear();
			_cts?.Cancel();
			_state = SupervisorState.Idle;
			_current = null;
		}

		StopDisposed();
		_cts?.Dispose();
	}

	private bool OnInstanceEnded(SupervisedLaunch launch, int exitCode, bool stopCurrent) {
		SupervisorStateChanged change;
		TimeSpan? scheduleDelay = null;
		int scheduleAttempt = 0;
		CancellationToken token = default;
		bool cleanStop = false;
		bool tripped = false;

		lock (_gate) {
			if (_disposed || !ReferenceEquals(launch, _current) || _state != SupervisorState.Running) {
				return false; // intentional stop, a stopped predecessor's late exit, a duplicate, or already failed
			}

			if (!stopCurrent
				&& !_options.RequireExplicitHealth
				&& _clock.UtcNow - _startedAt >= _options.HealthyAfter) {
				_consecutiveCrashes = 0;
			}

			bool crash = exitCode != 0;
			bool restart = _options.Policy switch {
				RestartPolicy.Always => true,
				RestartPolicy.OnFailure => crash,
				_ => false,
			};

			if (!restart) {
				_state = SupervisorState.Idle;
				cleanStop = true;
				change = new SupervisorStateChanged(SupervisorState.Idle, exitCode, _restartCount);
			} else {
				PruneRestartWindow(_clock.UtcNow);
				if (_recentRestarts.Count >= _options.MaxRestartsInWindow
					|| _consecutiveCrashes >= _options.MaxConsecutiveFailures) {
					_state = SupervisorState.Failed;
					tripped = true;
					change = new SupervisorStateChanged(SupervisorState.Failed, exitCode, _restartCount);
				} else {
					_consecutiveCrashes++;
					_recentRestarts.Enqueue(_clock.UtcNow);
					scheduleDelay = ComputeBackoff(_consecutiveCrashes);
					scheduleAttempt = _attempt + 1;
					token = _cts!.Token;
					_state = SupervisorState.BackingOff;
					change = new SupervisorStateChanged(SupervisorState.BackingOff, exitCode, _restartCount);
				}
			}

			QueueStateChangedLocked(change);
		}

		if (stopCurrent) {
			// The state transition above makes a synchronous exit callback stale before the stop delegate runs and
			// prevents a replacement generation from launching until this exact process has been terminated.
			SafeStop();
		}
		if (cleanStop) {
			Log(SupervisorLogLevel.Info, $"exited cleanly (code {exitCode}); not restarting");
		} else if (tripped) {
			Log(SupervisorLogLevel.Error, $"crashed too many times (code {exitCode}); giving up");
		} else if (scheduleDelay is TimeSpan delay) {
			Log(SupervisorLogLevel.Warning, $"exited (code {exitCode}); restarting in {delay.TotalMilliseconds:F0}ms");
			_ = RestartAfterDelayAsync(delay, scheduleAttempt, token);
		}

		return true;
	}

	private async Task RestartAfterDelayAsync(TimeSpan delay, int attempt, CancellationToken token) {
		try {
			await _clock.Delay(delay, token).ConfigureAwait(false);
		} catch (OperationCanceledException) {
			return; // stopped or disposed during backoff
		}

		SupervisedLaunch launch;
		lock (_gate) {
			if (_disposed || token.IsCancellationRequested || _state != SupervisorState.BackingOff) {
				return;
			}

			_state = SupervisorState.Running;
			_attempt = attempt;
			_restartCount++;
			_startedAt = _clock.UtcNow;
			_generation++;
			launch = new SupervisedLaunch(this, attempt, _generation);
			_current = launch;
			QueueStateChangedLocked(new SupervisorStateChanged(SupervisorState.Running, null, _restartCount));
		}

		Log(SupervisorLogLevel.Info, $"restarting (attempt {attempt})");
		Launch(launch);
	}

	private void Launch(SupervisedLaunch launch) {
		if (Disposed()) {
			return;
		}

		try {
			_start(launch);
		} catch (Exception ex) {
			Log(SupervisorLogLevel.Warning, $"launch failed: {ex.Message}");
			OnInstanceEnded(launch, exitCode: -1, stopCurrent: false);
		}

		// Dispose's stop may have run before this launch had a process to stop.
		if (Disposed()) {
			StopDisposed();
		}
	}

	private bool Disposed() {
		lock (_gate) {
			return _disposed;
		}
	}

	internal bool IsCurrentLaunch(SupervisedLaunch launch) {
		lock (_gate) {
			return ReferenceEquals(_current, launch);
		}
	}

	internal Task DrainObserversAsync() {
		lock (_gate) {
			return _notificationIdle.Task;
		}
	}

	private void SafeStop() {
		try {
			_stop();
		} catch (Exception ex) {
			Log(SupervisorLogLevel.Error, $"stop failed: {ex.Message}");
		}
	}

	// Dispose and a launch that outlived it stop one at a time, so Dispose returns only once the child is stopped.
	private void StopDisposed() {
		lock (_stopGate) {
			SafeStop();
		}
	}

	private void PruneRestartWindow(DateTimeOffset now) {
		var cutoff = now - _options.CrashLoopWindow;
		while (_recentRestarts.Count > 0 && _recentRestarts.Peek() < cutoff) {
			_recentRestarts.Dequeue();
		}
	}

	private TimeSpan ComputeBackoff(int consecutiveCrashes) {
		double grown = _options.InitialBackoff.TotalMilliseconds * Math.Pow(_options.BackoffMultiplier, consecutiveCrashes - 1);
		double capped = Math.Min(grown, _options.MaxBackoff.TotalMilliseconds);
		return TimeSpan.FromMilliseconds(capped);
	}

	private void QueueStateChangedLocked(SupervisorStateChanged change) {
		var handlers = StateChanged;
		if (handlers is null || Volatile.Read(ref _notificationsClosed) != 0) {
			return;
		}

		_notifications.Enqueue(new StateNotification(handlers, change));
		if (_notificationRunning) {
			return;
		}

		_notificationRunning = true;
		_notificationIdle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		ThreadPool.UnsafeQueueUserWorkItem(static supervisor => supervisor.DrainNotifications(), this, preferLocal: false);
	}

	private void DrainNotifications() {
		while (true) {
			StateNotification notification;
			TaskCompletionSource? idle = null;
			lock (_gate) {
				if (Volatile.Read(ref _notificationsClosed) != 0) {
					_notifications.Clear();
				}

				if (_notifications.Count > 0) {
					notification = _notifications.Dequeue();
				} else {
					_notificationRunning = false;
					idle = _notificationIdle;
					notification = null!;
				}
			}

			if (idle is not null) {
				idle.TrySetResult();
				return;
			}

			Deliver(notification);
		}
	}

	private void Deliver(StateNotification notification) {
		if (Volatile.Read(ref _notificationsClosed) != 0) {
			return;
		}

		foreach (Action<SupervisorStateChanged> handler in notification.Handlers.GetInvocationList()) {
			if (Volatile.Read(ref _notificationsClosed) != 0
				|| StateChanged?.GetInvocationList().Contains(handler) != true) {
				continue;
			}

			try {
				handler(notification.Change);
			} catch (Exception) {
			}
		}
	}

	private void Log(SupervisorLogLevel level, string message) {
		var sink = _log;
		if (sink is null) {
			return;
		}

		var entry = new SupervisorLogEntry(Name, level, message);
		_logDiagnostics!.Run($"{Name} {level}: {message}", () => sink(entry));
	}

	private static TaskCompletionSource CompletedNotification() {
		var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		completion.SetResult();
		return completion;
	}

	private sealed record StateNotification(Action<SupervisorStateChanged> Handlers, SupervisorStateChanged Change);
}
