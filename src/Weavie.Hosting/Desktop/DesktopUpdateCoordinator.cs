using Weavie.Core.Configuration;

namespace Weavie.Hosting.Desktop;

/// <summary>Owns discovery and update policy for the lifetime of a packaged desktop process.</summary>
internal sealed class DesktopUpdateCoordinator : IDisposable {
	private static readonly TimeSpan CheckInterval = TimeSpan.FromHours(1);
	private readonly Lock _gate = new();
	private readonly SettingsStore _settings;
	private readonly TimeProvider _time;
	private readonly IDesktopReleaseDiscovery _discovery;
	private DesktopUpdatePreferences _policy;
	private DesktopUpdateStatus _status;
	private PeriodicTimer? _timer;
	private Check? _check;
	private DiscoveryResult? _lastResult;
	private Task _lastRun = Task.CompletedTask;
	private bool _started;
	private bool _disposed;

	internal DesktopUpdateCoordinator(DesktopPackageIdentity installed, SettingsStore settings, TimeProvider time, IDesktopReleaseDiscovery discovery) {
		Installed = installed;
		_settings = settings;
		_time = time;
		_discovery = discovery;
		_policy = Preferences;
		_status = new DesktopUpdateStatus(_policy.Channel, DesktopUpdatePhase.Idle, default, false, null);
		_settings.SettingChanged += OnSettingChanged;
		Workers.Changed += Reconsider;
	}

	internal DesktopPackageIdentity Installed { get; }
	internal DesktopUpdatePreferences Preferences => DesktopUpdateSettings.Read(_settings);
	internal DesktopWorkerObservations Workers { get; } = new();
	internal DesktopUpdateStatus Status {
		get { lock (_gate) { return _status; } }
	}

	internal event Action? PreferencesChanged;
	internal event Action? StatusChanged;

	internal void Start() {
		lock (_gate) {
			ObjectDisposedException.ThrowIf(_disposed, this);
			_started = true;
		}
		Reconsider();
	}

	internal Task<DesktopUpdateStatus> CheckAsync(CancellationToken cancellationToken) {
		cancellationToken.ThrowIfCancellationRequested();
		Task<DesktopUpdateStatus> result;
		bool changed;
		lock (_gate) {
			ObjectDisposedException.ThrowIf(_disposed, this);
			ApplyPreferences();
			result = BeginCheck(requested: true).Completion.Task;
			changed = UpdateStatus();
		}
		if (changed) {
			StatusChanged?.Invoke();
		}
		return result.WaitAsync(cancellationToken);
	}

	private void Reconsider() => Change(static () => { });

	private void OnSettingChanged(SettingChange change) {
		if (DesktopUpdateSettings.Includes(change.Key)) {
			Reconsider();
			PreferencesChanged?.Invoke();
		}
	}

	private void Change(Action action) {
		bool changed;
		lock (_gate) {
			if (_disposed) {
				return;
			}
			ApplyPreferences();
			action();
			changed = UpdateStatus();
		}
		if (changed) {
			StatusChanged?.Invoke();
		}
	}

	private void ApplyPreferences() {
		var next = Preferences;
		bool channelChanged = next.Channel != _policy.Channel;
		_policy = next;
		if (channelChanged) {
			CancelCheck();
			_lastResult = null;
		}
		if (next.Mode == DesktopUpdateMode.Off) {
			_timer?.Dispose();
			_timer = null;
			if (_check is { Requested: false }) {
				CancelCheck();
			}
			if (_lastResult is { Requested: false }) {
				_lastResult = null;
			}
			return;
		}
		if (!_started) {
			return;
		}
		if (_timer is null) {
			_timer = new PeriodicTimer(CheckInterval, _time);
			_ = PollAsync(_timer);
			BeginCheck(requested: false);
		} else if (channelChanged) {
			BeginCheck(requested: false);
		}
	}

	private async Task PollAsync(PeriodicTimer timer) {
		while (await timer.WaitForNextTickAsync().ConfigureAwait(false)) {
			Change(() => {
				if (ReferenceEquals(timer, _timer)) {
					BeginCheck(requested: false);
				}
			});
		}
	}

	private Check BeginCheck(bool requested) {
		if (_check is { } current) {
			current.Requested |= requested;
			return current;
		}
		var check = new Check(_policy.Channel, requested);
		_check = check;
		// A replacement check waits for its cancelled predecessor to release the trust cache.
		var previous = _lastRun;
		_lastRun = Task.Run(() => RunCheckAsync(check, previous));
		return check;
	}

	private async Task RunCheckAsync(Check check, Task previous) {
		using var stop = check.Stop;
		DesktopReleaseCatalog? catalog = null;
		string? error = null;
		try {
			await previous.ConfigureAwait(false);
			Reconsider();
			stop.Token.ThrowIfCancellationRequested();
			catalog = await _discovery.ReadAsync(check.Channel, Installed.Platform, stop.Token).ConfigureAwait(false);
		} catch (OperationCanceledException) when (stop.IsCancellationRequested) {
			// The superseded request has already been retired.
		} catch (Exception failure) {
			error = $"Could not check for desktop updates. {failure.Message}";
		}

		Change(() => {
			if (ReferenceEquals(_check, check)) {
				_check = null;
				_lastResult = new DiscoveryResult(catalog, error, check.Requested);
				check.Completion.TrySetResult(BuildStatus());
			}
		});
		await check.Cancellation.ConfigureAwait(false);
	}

	private void CancelCheck() {
		if (_check is { } check) {
			_check = null;
			check.Cancellation = check.Stop.CancelAsync();
			check.Completion.TrySetCanceled(check.Stop.Token);
		}
	}

	private bool UpdateStatus() {
		var next = BuildStatus();
		if (next == _status) {
			return false;
		}
		_status = next;
		return true;
	}

	private DesktopUpdateStatus BuildStatus() => _lastResult switch {
		{ Catalog: { } catalog } => DesktopUpdateStatus.Select(Installed, _policy, Workers.Current, catalog, _check is not null),
		{ Error: { } error } => new DesktopUpdateStatus(_policy.Channel, DesktopUpdatePhase.Failed, default, _check is not null, error),
		_ => new DesktopUpdateStatus(_policy.Channel, DesktopUpdatePhase.Idle, default, _check is not null, null),
	};

	/// <inheritdoc />
	public void Dispose() {
		lock (_gate) {
			if (_disposed) {
				return;
			}
			_disposed = true;
			_settings.SettingChanged -= OnSettingChanged;
			Workers.Changed -= Reconsider;
			_timer?.Dispose();
			CancelCheck();
		}
		_discovery.Dispose();
	}

	private sealed record DiscoveryResult(DesktopReleaseCatalog? Catalog, string? Error, bool Requested);

	private sealed class Check(DesktopUpdateChannel channel, bool requested) {
		internal DesktopUpdateChannel Channel { get; } = channel;
		internal bool Requested { get; set; } = requested;
		internal CancellationTokenSource Stop { get; } = new();
		internal Task Cancellation { get; set; } = Task.CompletedTask;
		internal TaskCompletionSource<DesktopUpdateStatus> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
	}
}
