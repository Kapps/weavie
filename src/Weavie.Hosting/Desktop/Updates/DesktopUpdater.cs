using System.Runtime.InteropServices;
using Weavie.Core.Configuration;
using Weavie.Hosting.Messaging;

namespace Weavie.Hosting.Desktop.Updates;

/// <summary>
/// Updates the desktop app on this device: one per process, shared by its windows. Checks and downloads on its own
/// as <c>updates.mode</c> allows, and replaces the app as the process exits. See docs/specs/desktop-updates.md.
/// </summary>
public sealed partial class DesktopUpdater : IDesktopUpdates {
	private static readonly TimeSpan CheckInterval = TimeSpan.FromHours(1);

	private readonly SettingsStore _settings;
	private readonly DesktopInstall _install;
	private readonly DesktopReleaseFeed _feed;
	private readonly TimeProvider _time;
	private readonly Lock _gate = new();
	private readonly List<DesktopWindow> _windows = [];
	private readonly Action _allowSuccessor;
	private readonly CancellationTokenSource _lifetime = new();
	private CancellationTokenSource _work = new();
	private bool _download;
	private DesktopUpdateState _state;
	private DesktopRelease? _ready;
	private bool _started;
	private bool _ignoreServers;

	internal DesktopUpdater(
		SettingsStore settings, DesktopInstall install, DesktopReleaseFeed feed, UpdateBuild installed, TimeProvider time, Action allowSuccessor) {
		_settings = settings;
		_install = install;
		_feed = feed;
		_time = time;
		_allowSuccessor = allowSuccessor;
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

	/// <summary>
	/// The updater of the desktop app this process runs. A local build has no release to follow.
	/// <paramref name="transport"/> has to speak TLS 1.3, the only version Sigstore's server accepts.
	/// <paramref name="allowSuccessor"/> lets a process this one starts outlive it.
	/// </summary>
	public static IDesktopUpdates ForThisApp(SettingsStore settings, HttpMessageHandler transport, Action allowSuccessor) {
		ArgumentNullException.ThrowIfNull(allowSuccessor);
		var version = Version.Parse(HostCore.BuildNumber);
		var installed = new UpdateBuild(version.ToString(3), version.Revision);
		string archivePrefix = $"weavie-{RuntimeInformation.RuntimeIdentifier}.";
		// A local build follows only the unsigned fixture feed of the desktop tests; a published one never reads it.
		string? fixture = version.Revision == 0 ? Environment.GetEnvironmentVariable("WEAVIE_FAKE_UPDATES") : null;
		if (version.Revision == 0 && fixture is null) {
			return NoDesktopUpdates.Instance;
		}

		var install = new DesktopInstall(Environment.ProcessPath!);
		if (install.Superseded) {
			// This process may have loaded files that have been replaced since.
			install.Dispose();
			allowSuccessor();
			install.Relaunch(Environment.GetCommandLineArgs()[1..]);
			Environment.Exit(0);
		}

		// Bounds what is read into memory. The archive goes to disk, with a limit of its own.
		var http = new HttpClient(transport) { MaxResponseContentBufferSize = 64 << 20 };
		http.DefaultRequestHeaders.UserAgent.ParseAdd("weavie-desktop");
		var feed = fixture is null
			? new DesktopReleaseFeed(http, "https://api.github.com/repos/Kapps/weavie", archivePrefix, (bundle, sha256, ct) => ReleaseAttestation.VerifySignatureAsync(http, bundle, sha256, ct))
			: new DesktopReleaseFeed(http, fixture, archivePrefix, (_, _, _) => Task.CompletedTask);
		return new DesktopUpdater(settings, install, feed, installed, TimeProvider.System, allowSuccessor);
	}

	IDisposable IDesktopUpdates.Attach(HostMessageBus host, Func<IReadOnlyList<RestartRisk>> risks, Action quit) {
		var window = new DesktopWindow(risks, quit);
		Add(window);
		return new DesktopUpdateFeature(this, window, host);
	}

	internal void Add(DesktopWindow window) {
		lock (_gate) {
			_windows.Add(window);
		}
	}

	/// <summary>
	/// Forgets a closed window and its servers. Only the next check shows and acts on that, because quitting closes every
	/// window and must not make a newer build eligible.
	/// </summary>
	internal void Remove(DesktopWindow window) {
		lock (_gate) {
			_windows.Remove(window);
		}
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

		try {
			return new DesktopUpdateOpened(State, _install.Settle());
		} finally {
			_settings.SettingChanged += OnSettingChanged;
			_ = PollAsync();
		}
	}

	/// <summary>Looks for an update now, and downloads it when <paramref name="download"/>; returns once the search is done.</summary>
	internal async Task CheckAsync(bool download) {
		var ct = Begin(UpdateWork.Checking);
		string channel;
		int ceiling;
		lock (_gate) {
			_download = download;
			(channel, ceiling) = (_state.Channel, Ceiling);
		}

		await RunAsync("Couldn't check for updates", ct, async () => {
			var (newest, held) = await _feed.FindAsync(channel, State.Installed.Build, ceiling, ct).ConfigureAwait(false);
			bool fetch = newest is not null && newest != _ready && download && _install.Blocked is null;
			Set(ct, state => {
				// A build found without downloading it takes the place of the older one that is ready.
				if (newest is null || (!download && newest != _ready)) {
					_ready = null;
				}

				return state with {
					Work = fetch ? UpdateWork.Downloading : UpdateWork.Idle,
					Checked = true,
					Available = newest?.Name,
					Ready = _ready?.Name,
					Held = held?.Name,
					Servers = ServerNames,
				};
			});
			if (fetch) {
				_ = RunAsync("Couldn't download the update", ct, () => DownloadAsync(newest!, ct));
			}
		}).ConfigureAwait(false);
	}

	/// <summary>Records the build of a server <paramref name="window"/> has loaded sessions on, which a stable update won't go past.</summary>
	internal void SetServer(DesktopWindow window, ServerBuild server) {
		bool reconsider;
		lock (_gate) {
			int before = Ceiling;
			bool changed = server.Build is null ? window.Servers.Remove(server.Server) : window.Servers.GetValueOrDefault(server.Server) != server;
			if (!changed) {
				return;
			}

			if (server.Build is not null) {
				window.Servers[server.Server] = server;
			}

			_state = _state with { Servers = ServerNames };
			reconsider = Ceiling != before;
		}

		if (reconsider) {
			Reconsider();
		} else {
			Changed?.Invoke();
		}
	}

	private IEnumerable<ServerBuild> Servers => _windows.SelectMany(window => window.Servers.Values);

	private string[] ServerNames => [.. Servers.Select(server => server.Name).Distinct()];

	private int Ceiling =>
		_ignoreServers || _state.Channel == UpdateSettings.Latest ? int.MaxValue : Servers.Max(server => server.Build) ?? int.MaxValue;

	// A build past the new ceiling is withdrawn at once. Looking for a better one takes a request, which Off makes only
	// to finish what the user asked for.
	private void Reconsider() {
		bool check;
		lock (_gate) {
			check = _state.Mode != UpdateSettings.Off || _state.Work is UpdateWork.Checking or UpdateWork.Downloading;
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
				// Work still running is worth more than a new check, which would end it.
				if (State is { Work: UpdateWork.Idle, Mode: not UpdateSettings.Off }) {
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
			_install.DeleteArchives(except: release);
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
			// .NET's message for a failed TLS handshake says only to see the inner exception.
			var cause = ex is HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError } ? ex.GetBaseException() : ex;
			Set(ct, state => state with { Work = UpdateWork.Idle, Failure = $"{failure}: {cause.Message}" });
		}
	}

	// Starts work that ends whatever ran before it. A changed setting or server, and the quit, end it the same way.
	private CancellationToken Begin(UpdateWork work) {
		CancellationToken ct;
		lock (_gate) {
			_work.Cancel();
			_work = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
			ct = _work.Token;
		}

		Set(ct, state => state with { Work = work, Failure = null });
		return ct;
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
