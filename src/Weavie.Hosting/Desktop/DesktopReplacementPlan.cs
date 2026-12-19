namespace Weavie.Hosting.Desktop;

internal sealed record DesktopReplacementPlan(Guid StagingId, DesktopPackageIdentity Running, DesktopPackageIdentity Target,
	string InstalledFingerprint, string ReplacementFingerprint, string? MacTeam) {
	internal static string StagingPath(string installed, Guid stagingId) =>
		Path.Combine(Path.GetDirectoryName(installed)!, $".weavie-update-{stagingId:N}");

	internal DesktopPreparedReplacement Bind(string parentExecutable, string helperExecutable, DesktopInstallLayout layout) {
		if (StagingId == Guid.Empty || Running.Platform != layout.Platform || Target.Platform != layout.Platform
			|| Running.Build <= 0 || Target.Build <= Running.Build || layout.IsMac != !string.IsNullOrEmpty(MacTeam)
			|| !DesktopReleaseManifest.IsHash(InstalledFingerprint, 64) || !DesktopReleaseManifest.IsHash(ReplacementFingerprint, 64)) {
			throw new InvalidDataException("The desktop handoff does not identify a newer package for this installation.");
		}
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
