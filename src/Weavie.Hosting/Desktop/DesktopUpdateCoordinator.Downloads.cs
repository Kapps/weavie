namespace Weavie.Hosting.Desktop;

internal sealed partial class DesktopUpdateCoordinator {
	private Download? _download;
	private CompletedDownload? _downloaded;
	private DownloadFailure? _downloadFailure;
	private Task _lastDownload = Task.CompletedTask;

	internal DesktopDownloadedArchive? Downloaded {
		get { lock (_gate) { return _downloaded?.Archive; } }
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
			if (selection.Channel != channel || selection.Selection.Build != build || _lastResult is not { Catalog: { } catalog } discovered) {
				throw new InvalidOperationException("The desktop update offer changed. Check the current offer before downloading.");
			}
			var target = DownloadTarget.For(catalog, build);
			if (_downloaded?.Target == target) {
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
			_downloaded = null;
			_downloadFailure = null;
			return;
		}

		var target = DownloadTarget.For(catalog, build);
		if (_downloaded is { } completed && completed.Target != target
			&& (completed.Target.Channel != target.Channel || completed.Target.Build >= build
				|| (target.Channel == DesktopUpdateChannel.Stable && !catalog.History.Any(entry => entry.Build == completed.Target.Build
					&& entry.Sha256 == completed.Target.ManifestSha256)))) {
			_downloaded = null;
		}
		if (_download is { } working && working.Target != target) {
			CancelDownload();
		}
		if (_downloadFailure is { } failed && failed.Target != target) {
			_downloadFailure = null;
		}
		if (_started && _policy.Mode != DesktopUpdateMode.Off && _downloaded?.Target != target && _downloadFailure is null) {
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
				if (archive is not null) {
					_downloaded = new CompletedDownload(download.Target, archive);
				} else if (error is not null) {
					_downloadFailure = new DownloadFailure(download.Target, $"Could not download the desktop update. {error.Message}");
				}
				download.Completion.TrySetResult(DescribeDownload(BuildStatus()));
				if (error is DesktopLatestMovedException && download.RecoverLatest && _policy.Mode != DesktopUpdateMode.Off) {
					_lastResult = null;
					BeginCheck(requested: false, recoverLatest: false);
				}
			}
		});
		await download.Cancellation.ConfigureAwait(false);
	}

	private void CancelDownload() {
		if (_download is { } download) {
			_download = null;
			download.Cancel();
		}
	}

	private DesktopUpdateStatus DescribeDownload(DesktopUpdateStatus selection) => selection with {
		DownloadingBuild = _download?.Target.Build,
		DownloadedBuild = _downloaded?.Target.Build,
		DownloadError = _downloadFailure?.Reason,
	};

	private sealed record DownloadTarget(DesktopUpdateChannel Channel, int Build, string ManifestSha256, long? RollingReleaseId) {
		internal static DownloadTarget For(DesktopReleaseCatalog catalog, int build) => new(catalog.Channel, build,
			build == catalog.Head.Identity.Build ? catalog.Head.Evidence.ManifestSha256 : catalog.History.Single(entry => entry.Build == build).Sha256,
			catalog.Channel == DesktopUpdateChannel.Latest ? catalog.Head.ReleaseId : null);
	}

	private sealed class Download(DesktopReleaseCatalog catalog, DownloadTarget target, bool recoverLatest) : UpdateOperation {
		internal DesktopReleaseCatalog Catalog { get; } = catalog;
		internal DownloadTarget Target { get; } = target;
		internal bool RecoverLatest { get; } = recoverLatest;
	}

	private sealed record CompletedDownload(DownloadTarget Target, DesktopDownloadedArchive Archive);
	private sealed record DownloadFailure(DownloadTarget Target, string Reason);
}
