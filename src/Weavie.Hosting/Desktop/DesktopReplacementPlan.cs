namespace Weavie.Hosting.Desktop;

internal sealed record DesktopUpdaterComponents(string HelperSha256, string? MacPtySha256);

internal sealed record DesktopReplacementPlan(Guid StagingId, DesktopPackageIdentity Running, DesktopPackageIdentity Target,
	string InstalledFingerprint, string ReplacementFingerprint, string? MacTeam) {
	public required DesktopUpdaterComponents UpdaterComponents { get; init; }

	internal static string StagingPath(string installed, Guid stagingId) =>
		Path.Combine(Path.GetDirectoryName(installed)!, $".weavie-update-{stagingId:N}");

	internal void Validate(DesktopInstallLayout layout) {
		if (StagingId == Guid.Empty || Running.Platform != layout.Platform || Target.Platform != layout.Platform
			|| Running.Build <= 0 || Target.Build <= Running.Build || layout.IsMac != !string.IsNullOrEmpty(MacTeam)
			|| !DesktopReleaseManifest.IsHash(InstalledFingerprint, 64) || !DesktopReleaseManifest.IsHash(ReplacementFingerprint, 64)
			|| !DesktopReleaseManifest.IsHash(UpdaterComponents.HelperSha256, 64)
			|| (layout.IsMac ? !DesktopReleaseManifest.IsHash(UpdaterComponents.MacPtySha256, 64) : UpdaterComponents.MacPtySha256 is not null)) {
			throw new InvalidDataException("The desktop handoff does not identify a newer package for this installation.");
		}
	}

	internal DesktopPreparedReplacement Bind(string parentExecutable, string helperExecutable, DesktopInstallLayout layout) {
		Validate(layout);
		string installed = layout.FindInstalledRoot(parentExecutable);
		var prepared = new DesktopPreparedReplacement(layout, installed, this, source: null);
		string expected = Path.Combine(prepared.StagingRoot, Path.GetFileName(layout.HelperPath));
		var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
		if (!Path.GetFullPath(helperExecutable).Equals(expected, comparison)) {
			throw new InvalidDataException("The updater was not launched from the private staging area beside the running Weavie installation.");
		}
		DesktopInstallLayout.RequireOrdinary(new DirectoryInfo(prepared.StagingRoot));
		return prepared;
	}
}
