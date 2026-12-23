using System.Runtime.InteropServices;
using Weavie.Core.Configuration;
using Weavie.Hosting.Messaging;

namespace Weavie.Hosting.Desktop.Updates;

/// <summary>
/// Updates the desktop app on this device: one per process, shared by its windows. Checks and downloads on its own
/// as <c>updates.mode</c> allows, and replaces the app as the process exits. See docs/specs/desktop-updates.md.
/// </summary>
public sealed class DesktopUpdater : IDesktopUpdates {
	private static readonly TimeSpan CheckInterval = TimeSpan.FromHours(1);

	private readonly SettingsStore _settings;
	private readonly DesktopInstall _install;
	private readonly DesktopReleaseFeed _feed;
	private readonly TimeProvider _time;
	private readonly Lock _gate = new();
	private readonly Dictionary<string, int> _servers = new(StringComparer.Ordinal);
	private readonly List<Func<IReadOnlyList<RestartRisk>>> _windows = [];
	private readonly CancellationTokenSource _lifetime = new();
	private CancellationTokenSource _work = new();
	private bool _download;
	private DesktopUpdateState _state;
	private DesktopRelease? _ready;
	private DesktopRelease? _restarting;
	private bool _started;
	private bool _ignoreServers;

	internal DesktopUpdater(SettingsStore settings, DesktopInstall install, DesktopReleaseFeed feed, UpdateBuild installed, TimeProvider time) {
		_settings = settings;
		_install = install;
		_feed = feed;
		_time = time;
		_ignoreServers = settings.RequireBool(UpdateSettings.IgnoreServerVersions);
		_state = new DesktopUpdateState {
			Installed = installed,
			Mode = settings.RequireString(UpdateSettings.Mode),
			Channel = settings.RequireString(UpdateSettings.Channel),
			Blocked = install.Blocked,
			OnQuit = install.OnQuit,
		};
	}

	internal event Action? Changed;

	internal DesktopUpdateState State {
		get {
			lock (_gate) {
				return _state;
			}
		}
	}

	/// <summary>The updater of the desktop app this process runs. A local build has no release to follow.</summary>
	public static IDesktopUpdates ForThisApp(SettingsStore settings) {
		var version = Version.Parse(HostCore.BuildNumber);
		var installed = new UpdateBuild(version.ToString(3), version.Revision);
		string archivePrefix = $"weavie-{RuntimeInformation.RuntimeIdentifier}.";
		// A local build follows only the unsigned fixture feed of the desktop tests; a published one never reads it.
		string? fixture = version.Revision == 0 ? Environment.GetEnvironmentVariable("WEAVIE_FAKE_UPDATES") : null;
		if (version.Revision == 0 && fixture is null) {
			return NoDesktopUpdates.Instance;
		}

		var http = new HttpClient();
		http.DefaultRequestHeaders.UserAgent.ParseAdd("weavie-desktop");
		var feed = fixture is null
			? new DesktopReleaseFeed(http, "https://api.github.com/repos/Kapps/weavie", archivePrefix, ReleaseAttestation.VerifySignatureAsync)
			: new DesktopReleaseFeed(http, fixture, archivePrefix, (_, _, _) => Task.CompletedTask);
		return new DesktopUpdater(settings, new DesktopInstall(Environment.ProcessPath!), feed, installed, TimeProvider.System);
	}

	IDisposable IDesktopUpdates.Attach(HostMessageBus host, Func<IReadOnlyList<RestartRisk>> risks, Action quit) {
		lock (_gate) {
			_windows.Add(risks);
		}

		return new DesktopUpdateFeature(this, host, quit, () => {
			lock (_gate) {
				_windows.Remove(risks);
			}
		});
	}

	/// <summary>
	/// The state for a page that just loaded. The first one proves this copy works: it settles the last install, reports
	/// it, and starts the checks.
	/// </summary>
	internal DesktopUpdateOpened Open() {
		lock (_gate) {
			if (_started) {
				return new DesktopUpdateOpened(_state, null);
			}

			_started = true;
		}

		var outcome = _install.Settle();
		_settings.SettingChanged += OnSettingChanged;
		_ = PollAsync();
		return new DesktopUpdateOpened(State, outcome);
	}

	/// <summary>Looks for an update now, and downloads it when <paramref name="download"/>; returns once the search is done.</summary>
	internal async Task CheckAsync(bool download) {
		CancellationToken ct;
		string channel;
		int ceiling;
		lock (_gate) {
			_work.Cancel();
			_work = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
			_download = download;
			ct = _work.Token;
			(channel, ceiling) = (_state.Channel, Ceiling);
		}

		Set(ct, state => state with { Work = UpdateWork.Checking, Failure = null });
		await RunAsync("Couldn't check for updates", ct, async () => {
			var (newest, held) = await _feed.FindAsync(channel, State.Installed.Build, ceiling, ct).ConfigureAwait(false);
			bool fetch = newest is not null && download && _install.Blocked is null;
			Set(ct, state => {
				if (newest is null) {
					_ready = null;
				}

				return state with {
					Work = fetch ? UpdateWork.Downloading : UpdateWork.Idle,
					Checked = true,
					Available = newest?.Name,
					Ready = _ready?.Name,
					Held = held?.Name,
				};
			});
			if (fetch) {
				_ = RunAsync("Couldn't download the update", ct, () => DownloadAsync(newest!, ct));
			}
		}).ConfigureAwait(false);
	}

	/// <summary>Chooses whether the next quit installs the downloaded update; it asks for one install, then expires.</summary>
	internal void InstallOnQuit(bool on) {
		lock (_gate) {
			if (on && _ready is null) {
				throw new InvalidOperationException("No update is ready to install.");
			}

			_install.OnQuit = on;
			_state = _state with { OnQuit = on };
		}

		Changed?.Invoke();
	}

	/// <summary>
	/// Restarts into the downloaded update through <paramref name="quit"/>, unless the target or what the restart would
	/// end is no longer what the user accepted: then nothing happens and the current list comes back.
	/// </summary>
	internal async Task<RestartReview> RestartAsync(RestartRequest request, Action quit) {
		var (release, review) = Review(request);
		if (!review.Restarting) {
			return review;
		}

		if (!_install.TryClaim()) {
			throw new InvalidOperationException("Weavie is also open in another window started from this copy. Close it, then restart.");
		}

		try {
			await Task.Run(() => _install.Unpack(release)).ConfigureAwait(false);
			(var target, review) = Review(request);
			if (review.Restarting && target == release) {
				_restarting = release;
				quit();
				return review;
			}
		} catch {
			_install.Share();
			throw;
		}

		_install.Share();
		return review with { Restarting = false };
	}

	/// <inheritdoc/>
	public void InstallOnExit(Action allowSuccessor) {
		ArgumentNullException.ThrowIfNull(allowSuccessor);
		_lifetime.Cancel();
		var release = _restarting ?? (State.Mode == UpdateSettings.Always || _install.OnQuit ? _ready : null);
		// While another process runs from this copy, the install waits for that one to quit.
		if (release is null || (_restarting is null && !_install.TryClaim())) {
			return;
		}

		UpdateOutcome outcome;
		try {
			if (_restarting is null) {
				_install.Unpack(release);
			}

			_install.Replace();
			outcome = new UpdateOutcome(true, $"Weavie updated to {release.Name}.");
		} catch (Exception ex) {
			outcome = new UpdateOutcome(false, $"Weavie couldn't install {release.Name}: {ex.Message}");
		}

		Console.WriteLine($"[updates] {outcome.Message}");
		_install.OnQuit = false;
		_install.Record(outcome);
		_install.Dispose();
		if (_restarting is not null) {
			allowSuccessor();
			_install.Relaunch();
		}
	}

	/// <summary>Records the build of a server with loaded sessions, which a stable update won't go past.</summary>
	internal void SetServer(ServerBuild server) {
		lock (_gate) {
			int before = Ceiling;
			if (server.Build is { } build) {
				_servers[server.Server] = build;
			} else {
				_servers.Remove(server.Server);
			}

			if (Ceiling == before) {
				return;
			}
		}

		Reconsider();
	}

	private int Ceiling =>
		_servers.Count == 0 || _ignoreServers || _state.Channel == UpdateSettings.Latest ? int.MaxValue : _servers.Values.Max();

	// A build past the new ceiling is withdrawn at once. Looking for a better one takes a request, which Off makes only
	// to finish what the user asked for.
	private void Reconsider() {
		bool check;
		lock (_gate) {
			check = _state.Mode != UpdateSettings.Off || _state.Work != UpdateWork.Idle;
			_work.Cancel();
			if (_ready?.Build > Ceiling) {
				_ready = null;
			}

			_state = _state with { Work = UpdateWork.Idle, Ready = _ready?.Name };
			if (_state.Available?.Build > Ceiling) {
				_state = _state with { Available = null, Held = _state.Held ?? _state.Available };
			}
		}

		Changed?.Invoke();
		if (check) {
			_ = CheckAsync(_state.Mode != UpdateSettings.Off || _download);
		}
	}

	private void OnSettingChanged(SettingChange change) {
		if (change.Key is not (UpdateSettings.Mode or UpdateSettings.Channel or UpdateSettings.IgnoreServerVersions)) {
			return;
		}

		string mode = _settings.RequireString(UpdateSettings.Mode);
		string channel = _settings.RequireString(UpdateSettings.Channel);
		bool ignoreServers = _settings.RequireBool(UpdateSettings.IgnoreServerVersions);
		lock (_gate) {
			// The user asked for that install under the old settings, and turning updates off ends work in progress.
			_install.OnQuit = false;
			_work.Cancel();
			_ignoreServers = ignoreServers;
			if (channel != _state.Channel) {
				_ready = null;
				_state = _state with { Available = null, Held = null };
			}

			_state = _state with { Mode = mode, Channel = channel, Work = UpdateWork.Idle, OnQuit = false };
		}

		Reconsider();
	}

	private async Task PollAsync() {
		using var timer = new PeriodicTimer(CheckInterval, _time);
		try {
			do {
				// A download still running is the last check's; starting over would only delay it.
				if (State is { Work: not UpdateWork.Downloading, Mode: not UpdateSettings.Off }) {
					await CheckAsync(download: true).ConfigureAwait(false);
				}
			} while (await timer.WaitForNextTickAsync(_lifetime.Token).ConfigureAwait(false));
		} catch (OperationCanceledException) {
			// The app is quitting.
		}
	}

	private async Task DownloadAsync(DesktopRelease release, CancellationToken ct) {
		if (!_install.HasArchive(release)) {
			await _feed.DownloadAsync(release, _install.ArchivePath(release), ct).ConfigureAwait(false);
		}

		Set(ct, state => {
			_install.KeepOnly(release);
			_ready = release;
			return state with { Work = UpdateWork.Idle, Ready = release.Name };
		});
	}

	private async Task RunAsync(string failure, CancellationToken ct, Func<Task> work) {
		try {
			await work().ConfigureAwait(false);
		} catch (OperationCanceledException) when (ct.IsCancellationRequested) {
			// A newer check, a changed setting or the quit took over.
		} catch (Exception ex) {
			Console.Error.WriteLine($"[updates] {failure}: {ex}");
			Set(ct, state => state with { Work = UpdateWork.Idle, Failure = $"{failure}: {ex.Message}" });
		}
	}

	private (DesktopRelease Release, RestartReview Review) Review(RestartRequest request) {
		DesktopRelease release;
		Func<IReadOnlyList<RestartRisk>>[] windows;
		lock (_gate) {
			release = _ready ?? throw new InvalidOperationException("No update is ready to install.");
			windows = [.. _windows];
		}

		RestartRisk[] risks = [.. windows.SelectMany(window => window())];
		bool accepted = request.Build == release.Build && !risks.Except(request.Accepted).Any();
		return (release, new RestartReview(accepted, release.Name, risks));
	}

	// Applies a change of the work `ct` belongs to; once that work is superseded, it no longer has a say.
	private void Set(CancellationToken ct, Func<DesktopUpdateState, DesktopUpdateState> change) {
		lock (_gate) {
			if (ct.IsCancellationRequested) {
				return;
			}

			_state = change(_state);
		}

		Changed?.Invoke();
	}
}
