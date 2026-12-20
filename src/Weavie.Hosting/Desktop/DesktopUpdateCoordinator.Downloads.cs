namespace Weavie.Hosting.Desktop;

internal sealed partial class DesktopUpdateCoordinator {
	private Download? _download;
	private readonly Dictionary<int, CompletedDownload> _verifiedDownloads = [];
	private DownloadFailure? _downloadFailure;
	private Task _lastDownload = Task.CompletedTask;

	internal DesktopDownloadedArchive? Downloaded {
		get { lock (_gate) { return ReadyDownload(BuildStatus())?.Archive; } }
	}

	/// <summary>Explicitly downloads the build the caller saw in a check result.</summary>
	internal Task<DesktopUpdateStatus> DownloadAsync(DesktopUpdateChannel channel, int build, CancellationToken cancellationToken) {
		cancellationToken.ThrowIfCancellationRequested();
		Task<DesktopUpdateStatus> result;
		bool changed;
		lock (_gate) {
			ObjectDisposedException.ThrowIf(_disposed, this);
			ApplyPreferences();
			var selection = BuildStatus();
			if (selection.Channel != channel || selection.Selection.Build != build || _lastResult is not { Catalog: { } catalog, Error: null } discovered) {
				throw new InvalidOperationException("The desktop update offer changed. Check the current offer before downloading.");
			}
			var target = DownloadTarget.For(catalog, build);
			if (HasVerifiedDownload(target)) {
				return Task.FromResult(DescribeDownload(selection));
			}
			_downloadFailure = null;
			result = BeginDownload(catalog, target, discovered.RecoverLatest).Completion.Task;
			changed = UpdateStatus();
		}
		if (changed) {
			StatusChanged?.Invoke();
		}
		return result.WaitAsync(cancellationToken);
	}

	private void ReconcileDownload(DesktopUpdateStatus selection) {
		if (selection.Selection.Build is not int build || _lastResult is not { Catalog: { } catalog } discovered) {
			CancelDownload();
			_downloadFailure = null;
			return;
		}

		var target = DownloadTarget.For(catalog, build);
		if (_download is { } working && working.Target != target) {
			CancelDownload();
		}
		if (_downloadFailure is { } failed && failed.Target != target) {
			_downloadFailure = null;
		}
		if (_started && _policy.Mode != DesktopUpdateMode.Off && discovered.Error is null && !HasVerifiedDownload(target) && _downloadFailure is null) {
			BeginDownload(catalog, target, discovered.RecoverLatest);
		}
	}

	private Download BeginDownload(DesktopReleaseCatalog catalog, DownloadTarget target, bool recoverLatest) {
		if (_download is { } running && running.Target == target) {
			return running;
		}
		CancelDownload();
		var download = new Download(catalog, target, recoverLatest);
		_download = download;
		var previous = _lastDownload;
		_lastDownload = Task.Run(() => RunDownloadAsync(download, previous));
		return download;
	}

	private async Task RunDownloadAsync(Download download, Task previous) {
		using var stop = download.Stop;
		DesktopDownloadedArchive? archive = null;
		Exception? error = null;
		try {
			await previous.ConfigureAwait(false);
			Reconsider();
			stop.Token.ThrowIfCancellationRequested();
			archive = await _releases.DownloadAsync(download.Catalog, download.Target.Build, stop.Token).ConfigureAwait(false);
		} catch (OperationCanceledException) when (stop.IsCancellationRequested) {
			// A cancelled download has already been retired by the coordinator.
		} catch (Exception failure) {
			error = failure;
		}

		try {
			Change(() => {
				// Worker observations can change before their notification reaches this coordinator.
				var current = BuildStatus();
				if (ReferenceEquals(_download, download)) {
					if (_lastResult?.Catalog is not { } catalog || current.Selection.Build is not int build
						|| DownloadTarget.For(catalog, build) != download.Target) {
						CancelDownload();
						return;
					}
					_download = null;
					if (error is DesktopLatestMovedException) {
						_lastResult = new DiscoveryResult(null, $"{error.Message} Check for updates again.", _lastResult.Requested, false);
						ReleaseVerifiedDownloads();
						download.Completion.TrySetResult(DescribeDownload(BuildStatus()));
						if (download.RecoverLatest && _policy.Mode != DesktopUpdateMode.Off) {
							BeginCheck(requested: false, recoverLatest: false);
						}
						return;
					}
					if (archive is not null) {
						if (_verifiedDownloads.Remove(download.Target.Build, out var old)) {
							old.Archive.Dispose();
						}
						_verifiedDownloads[download.Target.Build] = new CompletedDownload(download.Target, archive);
						archive = null;
					} else if (error is not null) {
						_downloadFailure = new DownloadFailure(download.Target, $"Could not download the desktop update. {error.Message}");
					}
					download.Completion.TrySetResult(DescribeDownload(BuildStatus()));
				}
			});
		} finally {
			archive?.Dispose();
		}
		await download.Cancellation.ConfigureAwait(false);
	}

	private void CancelDownload() {
		if (_download is { } download) {
			_download = null;
			download.Cancel();
		}
	}

	private bool HasVerifiedDownload(DownloadTarget target) =>
		_verifiedDownloads.TryGetValue(target.Build, out var download) && download.Target == target;

	private CompletedDownload? ReadyDownload(DesktopUpdateStatus selection) =>
		selection.Selection.Build is int eligible && _lastResult?.Catalog is { } catalog
			? _verifiedDownloads.Values.Where(download => download.Target.Build <= eligible && download.Target.IsIn(catalog))
				.MaxBy(download => download.Target.Build)
			: null;

	private void RetainVerifiedDownloads(DesktopReleaseCatalog catalog) {
		foreach (var (build, download) in _verifiedDownloads) {
			if (!download.Target.IsIn(catalog)) {
				_verifiedDownloads.Remove(build);
				download.Archive.Dispose();
			}
		}
	}

	private void ReleaseVerifiedDownloads() {
		foreach (var download in _verifiedDownloads.Values) {
			download.Archive.Dispose();
		}
		_verifiedDownloads.Clear();
	}

	private DesktopUpdateStatus DescribeDownload(DesktopUpdateStatus selection) => selection with {
		DownloadingBuild = _download?.Target.Build,
		ReadyToInstall = PresentReadyDownload(ReadyDownload(selection)),
		DownloadError = _downloadFailure?.Reason,
		InstallRecovery = _installRecovery,
		InstallOnQuit = InstallOnQuit,
	};

	private sealed record DownloadTarget(DesktopUpdateChannel Channel, int Build, string ManifestSha256, long? RollingReleaseId) {
		internal static DownloadTarget For(DesktopReleaseCatalog catalog, int build) => new(catalog.Channel, build,
			build == catalog.Head.Identity.Build ? catalog.Head.Evidence.ManifestSha256 : catalog.History.Single(entry => entry.Build == build).Sha256,
			catalog.Channel == DesktopUpdateChannel.Latest ? catalog.Head.ReleaseId : null);

		internal bool IsIn(DesktopReleaseCatalog catalog) => Channel == catalog.Channel
			&& (Build == catalog.Head.Identity.Build ? this == For(catalog, Build)
				: Channel == DesktopUpdateChannel.Stable && catalog.History.Any(entry => entry.Build == Build && entry.Sha256 == ManifestSha256));
	}

	private sealed class Download(DesktopReleaseCatalog catalog, DownloadTarget target, bool recoverLatest) : UpdateOperation {
		internal DesktopReleaseCatalog Catalog { get; } = catalog;
		internal DownloadTarget Target { get; } = target;
		internal bool RecoverLatest { get; } = recoverLatest;
	}

	private sealed record CompletedDownload(DownloadTarget Target, DesktopDownloadedArchive Archive);
	private sealed record DownloadFailure(DownloadTarget Target, string Reason);
}
