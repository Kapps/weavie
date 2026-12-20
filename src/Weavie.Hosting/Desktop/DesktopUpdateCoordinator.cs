using System.Net;
using Weavie.Core.Configuration;

namespace Weavie.Hosting.Desktop;

/// <summary>Owns discovery and update policy for the lifetime of a packaged desktop process.</summary>
internal sealed partial class DesktopUpdateCoordinator : IDisposable {
	private static readonly TimeSpan CheckInterval = TimeSpan.FromHours(1);
	private readonly Lock _gate = new();
	private readonly SettingsStore _settings;
	private readonly TimeProvider _time;
	private readonly IDesktopReleaseSource _releases;
	private DesktopUpdatePreferences _policy;
	private DesktopUpdateStatus _status;
	private PeriodicTimer? _timer;
	private Check? _check;
	private DiscoveryResult? _lastResult;
	private Task _lastRun = Task.CompletedTask;
	private bool _started;
	private bool _disposed;

	internal DesktopUpdateCoordinator(DesktopPackageIdentity installed, SettingsStore settings, TimeProvider time, IDesktopReleaseSource releases) {
		Installed = installed;
		_settings = settings;
		_time = time;
		_releases = releases;
		ApplicationQuit = new(this);
		_policy = Preferences;
		_status = new DesktopUpdateStatus(_policy.Channel, DesktopUpdatePhase.Idle, default, false, null) {
			InstallOnQuit = InstallOnQuit,
		};
		_settings.SettingChanged += OnSettingChanged;
		Workers.Changed += Reconsider;
	}

	internal DesktopPackageIdentity Installed { get; }
	internal DesktopApplicationQuit ApplicationQuit { get; }
	internal DesktopUpdatePreferences Preferences => DesktopUpdateSettings.Read(_settings);
	internal DesktopWorkerObservations Workers { get; } = new();
	internal DesktopUpdateStatus Status {
		get { lock (_gate) { return _status; } }
	}

	internal event Action? PreferencesChanged;
	internal event Action? StatusChanged;

	internal DesktopUpdateSnapshot Snapshot() {
		lock (_gate) {
			return new DesktopUpdateSnapshot(Installed.Build, Installed.Version, _policy.Mode.ToString(), _status.Channel.ToString(),
				_status.Phase.ToString(), _status.Selection.Build, _status.Selection.NewestBuild, _status.Selection.WorkerCeiling, _status.IsChecking) {
				Detail = _status.Detail,
				DownloadingBuild = _status.DownloadingBuild,
				ReadyToInstall = _status.ReadyToInstall,
				DownloadError = _status.DownloadError,
				InstallRecovery = _status.InstallRecovery,
				ManualReleaseUrl = _status.ManualReleaseUrl,
				InstallOnQuit = _status.InstallOnQuit.ToString(),
				IgnoreServerVersions = _policy.IgnoreServerVersions,
			};
		}
	}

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
		bool turnedOff = next.Mode == DesktopUpdateMode.Off && _policy.Mode != DesktopUpdateMode.Off;
		_policy = next;
		if (channelChanged || next.Mode != DesktopUpdateMode.Ask) {
			_installOnNextQuit = false;
		}
		if (channelChanged || turnedOff) {
			CancelDownload();
			ReleaseVerifiedDownloads();
			PresentReadyDownload(null);
			_downloadFailure = null;
		}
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

	private Check BeginCheck(bool requested) => BeginCheck(requested, recoverLatest: true);

	private Check BeginCheck(bool requested, bool recoverLatest) {
		if (_check is { } current) {
			current.Requested |= requested;
			return current;
		}
		var check = new Check(_policy.Channel, requested, recoverLatest);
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
		bool transportFailure = false;
		try {
			await previous.ConfigureAwait(false);
			Reconsider();
			stop.Token.ThrowIfCancellationRequested();
			catalog = await _releases.ReadAsync(check.Channel, Installed.Platform, stop.Token).ConfigureAwait(false);
		} catch (OperationCanceledException) when (stop.IsCancellationRequested) {
			// The superseded request has already been retired.
		} catch (Exception failure) {
			error = $"Could not check for desktop updates. {failure.Message}";
			transportFailure = IsTransportFailure(failure);
		}

		Change(() => {
			if (ReferenceEquals(_check, check)) {
				_check = null;
				if (transportFailure && check.Channel == DesktopUpdateChannel.Stable && _lastResult?.Catalog is { } verified) {
					_lastResult = new DiscoveryResult(verified, error, _lastResult.Requested, check.RecoverLatest);
				} else {
					_lastResult = new DiscoveryResult(catalog, error, check.Requested, check.RecoverLatest);
				}
				if (catalog is not null) {
					RetainVerifiedDownloads(catalog);
					_downloadFailure = null;
				} else if (_lastResult.Catalog is null) {
					ReleaseVerifiedDownloads();
				}
				check.Completion.TrySetResult(DescribeDownload(BuildStatus()));
			}
		});
		await check.Cancellation.ConfigureAwait(false);
	}

	private static bool IsTransportFailure(Exception failure) => failure is OperationCanceledException
		or HttpRequestException { StatusCode: HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests or >= HttpStatusCode.InternalServerError }
		or HttpRequestException { HttpRequestError: HttpRequestError.ConnectionError or HttpRequestError.NameResolutionError or HttpRequestError.ResponseEnded }
		or HttpIOException { HttpRequestError: HttpRequestError.ConnectionError or HttpRequestError.ResponseEnded };

	private void CancelCheck() {
		if (_check is { } check) {
			_check = null;
			check.Cancel();
		}
	}

	private bool UpdateStatus() {
		var selection = BuildStatus();
		ReconcileDownload(selection);
		return PublishStatus(DescribeDownload(selection));
	}

	private bool PublishStatus(DesktopUpdateStatus next) {
		if (next == _status) {
			return false;
		}
		_status = next;
		return true;
	}

	private DesktopUpdateStatus BuildStatus() => _lastResult switch {
		{ Catalog: { } catalog, Error: { } error } =>
			DesktopUpdateStatus.Select(Installed, _policy, Workers.Current, catalog, _check is not null) with { Phase = DesktopUpdatePhase.Failed, Detail = error },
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
			CancelDownload();
			ReleaseVerifiedDownloads();
		}
		_releases.Dispose();
	}

	private sealed record DiscoveryResult(DesktopReleaseCatalog? Catalog, string? Error, bool Requested, bool RecoverLatest);

	private sealed class Check(DesktopUpdateChannel channel, bool requested, bool recoverLatest) : UpdateOperation {
		internal DesktopUpdateChannel Channel { get; } = channel;
		internal bool Requested { get; set; } = requested;
		internal bool RecoverLatest { get; } = recoverLatest;
	}

	private abstract class UpdateOperation {
		internal CancellationTokenSource Stop { get; } = new();
		internal Task Cancellation { get; private set; } = Task.CompletedTask;
		internal TaskCompletionSource<DesktopUpdateStatus> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

		internal void Cancel() {
			Cancellation = Stop.CancelAsync();
			Completion.TrySetCanceled(Stop.Token);
		}
	}
}
