namespace Weavie.Hosting.Desktop;

internal enum DesktopInstallOnQuit {
	None,
	Once,
	Always,
}

/// <summary>The ready update displayed to a user. Its ID changes with the displayed archive.</summary>
internal sealed record DesktopInstallOffer(Guid Id, DesktopUpdateChannel Channel, int Build);

/// <summary>The eligible archive captured before a confirmed quit tears down worker observations.</summary>
internal sealed record DesktopInstallDecision(DesktopDownloadedArchive Archive, bool Relaunch);

internal sealed partial class DesktopUpdateCoordinator {
	private bool _installOnNextQuit;
	private CompletedDownload? _presentedDownload;
	private DesktopInstallOffer? _presentedOffer;
	private DesktopInstallRecovery? _installRecovery;

	internal event Action<DesktopConfirmedRestart>? RestartRequested;

	internal DesktopRestartRisks RestartRisks { get; } = new();

	internal void ValidateRestartOffer(DesktopInstallOffer offer) {
		lock (_gate) {
			ObjectDisposedException.ThrowIf(_disposed, this);
			ApplyPreferences();
			RequireCurrentOffer(offer, ReadyDownload(BuildStatus()));
		}
	}

	/// <summary>Hands a confirmed, still eligible restart request to the native desktop.</summary>
	internal void RequestRestart(DesktopConfirmedRestart restart) {
		ValidateRestartOffer(restart.Offer);
		RestartRequested?.Invoke(restart);
	}

	internal bool SetInstallRecovery(DesktopInstallOffer offer, DesktopInstallRecovery? recovery) {
		bool changed;
		lock (_gate) {
			if (_disposed) {
				return false;
			}
			ApplyPreferences();
			var selection = BuildStatus();
			if (ReadyDownload(selection) is not { } ready || !ReferenceEquals(ready, _presentedDownload) || offer != _presentedOffer) {
				return false;
			}
			_installRecovery = recovery;
			changed = PublishStatus(DescribeDownload(selection));
		}
		if (changed) {
			StatusChanged?.Invoke();
		}
		return true;
	}

	/// <summary>Arms one ordinary quit after the user chooses Install on Next Quit for a ready update.</summary>
	internal void InstallOnNextQuit(DesktopUpdateChannel channel) {
		bool changed;
		lock (_gate) {
			ObjectDisposedException.ThrowIf(_disposed, this);
			ApplyPreferences();
			if (_policy.Mode != DesktopUpdateMode.Ask) {
				throw new InvalidOperationException("Install on Next Quit is available in Ask mode.");
			}
			if (channel != _policy.Channel || ReadyDownload(BuildStatus()) is null) {
				throw new InvalidOperationException("The desktop update is no longer ready. Check the current offer before scheduling installation.");
			}
			if (_installRecovery is not null) {
				throw new InvalidOperationException(DesktopInstallRecovery.BlockedMessage);
			}
			_installOnNextQuit = true;
			changed = UpdateStatus();
		}
		if (changed) {
			StatusChanged?.Invoke();
		}
	}

	/// <summary>Shows which archive could be installed on an ordinary quit without consuming consent.</summary>
	internal DesktopDownloadedArchive? PreviewQuitUpdate() => CaptureQuitUpdate(restart: null)?.Archive;

	internal (DesktopInstallDecision? Decision, IDisposable? Lease) HoldQuitUpdate(DesktopInstallOffer? restart) {
		lock (_gate) {
			var decision = CaptureQuitUpdate(restart);
			return (decision, decision?.Archive.Retain());
		}
	}

	/// <summary>Captures the eligible archive and the relaunch intent while all worker observations still exist.</summary>
	internal DesktopInstallDecision? CaptureQuitUpdate(DesktopInstallOffer? restart) {
		lock (_gate) {
			ObjectDisposedException.ThrowIf(_disposed, this);
			ApplyPreferences();
			var ready = ReadyDownload(BuildStatus());
			return restart is not null
				? new(RequireCurrentOffer(restart, ready).Archive, Relaunch: true)
				: InstallOnQuit != DesktopInstallOnQuit.None && ready is not null
					? new(ready.Archive, Relaunch: false)
					: null;
		}
	}

	internal void ConsumeQuitConsent() {
		bool changed;
		lock (_gate) {
			if (_disposed || !_installOnNextQuit) {
				return;
			}
			_installOnNextQuit = false;
			changed = PublishStatus(DescribeDownload(BuildStatus()));
		}
		if (changed) {
			StatusChanged?.Invoke();
		}
	}

	private DesktopInstallOnQuit InstallOnQuit => _installRecovery is not null ? DesktopInstallOnQuit.None
		: _policy.Mode == DesktopUpdateMode.Always ? DesktopInstallOnQuit.Always
		: _installOnNextQuit ? DesktopInstallOnQuit.Once : DesktopInstallOnQuit.None;

	private DesktopInstallOffer? PresentReadyDownload(CompletedDownload? download) {
		if (!ReferenceEquals(_presentedDownload, download)) {
			_presentedDownload = download;
			_presentedOffer = download is null ? null : new DesktopInstallOffer(Guid.NewGuid(), download.Target.Channel, download.Target.Build);
			_installRecovery = null;
		}
		return _presentedOffer;
	}

	private CompletedDownload RequireCurrentOffer(DesktopInstallOffer offer, CompletedDownload? ready) {
		if (ready is null || !ReferenceEquals(ready, _presentedDownload) || offer != _presentedOffer) {
			throw new InvalidOperationException("The ready desktop update changed. Review the current offer before installing.");
		}
		return ready;
	}
}
