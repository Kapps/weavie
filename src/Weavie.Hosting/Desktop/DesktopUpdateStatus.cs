namespace Weavie.Hosting.Desktop;

internal enum DesktopUpdatePhase {
	Idle,
	UpToDate,
	Waiting,
	Available,
	Failed,
}

/// <summary>The result of checking the selected channel under the current desktop policy.</summary>
internal sealed record DesktopUpdateStatus(DesktopUpdateChannel Channel, DesktopUpdatePhase Phase, DesktopUpdateSelection Selection,
	bool IsChecking, string? Detail) {

	internal const string ReleasePage = "https://github.com/" + DesktopProvenanceVerifier.Repository + "/releases";
	internal int? DownloadingBuild { get; init; }
	internal DesktopInstallOffer? ReadyToInstall { get; init; }
	internal int? DownloadedBuild => ReadyToInstall?.Build;
	internal DesktopInstallOnQuit InstallOnQuit { get; init; }
	internal string? DownloadError { get; init; }
	internal DesktopInstallRecovery? InstallRecovery { get; init; }
	internal string? ManualReleaseUrl => Phase == DesktopUpdatePhase.Failed || DownloadError is not null || InstallRecovery is not null
		? ReleasePage : null;

	internal static DesktopUpdateStatus Select(DesktopPackageIdentity installed, DesktopUpdatePreferences preferences, DesktopWorkerSnapshot workers,
		DesktopReleaseCatalog catalog, bool isChecking) {
		var selection = DesktopUpdateSelector.Select(installed.Build, preferences.Channel, catalog.Offers, workers.Workers, preferences.IgnoreServerVersions);
		if (selection.NewestBuild <= installed.Build) {
			string? detail = selection.NewestBuild < installed.Build
				? $"The newest {preferences.Channel} build ({selection.NewestBuild}) is older than your installed build ({installed.Build})."
				: null;
			return new DesktopUpdateStatus(preferences.Channel, DesktopUpdatePhase.UpToDate, selection, isChecking, detail);
		}
		if (preferences.Channel == DesktopUpdateChannel.Stable && !preferences.IgnoreServerVersions && workers.AwaitingCatalogs) {
			return new DesktopUpdateStatus(preferences.Channel, DesktopUpdatePhase.Waiting, selection with { Build = null }, isChecking,
				"Waiting for connected servers to report their loaded sessions.");
		}
		if (selection.Build is null) {
			return new DesktopUpdateStatus(preferences.Channel, DesktopUpdatePhase.Waiting, selection, isChecking,
				$"Waiting for an update at or below server build {selection.WorkerCeiling}.");
		}
		return new DesktopUpdateStatus(preferences.Channel, DesktopUpdatePhase.Available, selection, isChecking, null);
	}
}
