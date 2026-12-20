namespace Weavie.Hosting.Desktop;

internal sealed record DesktopInstallRecovery(string Destination, string Instructions) {
	internal const string BlockedMessage = "Update blocked by installation permissions";

	internal static DesktopInstallRecovery ForProtectedLocation(string destination, DesktopInstallLayout layout) =>
		new(destination, layout.IsMac
			? "Move Weavie.app to a writable folder in Finder or ask an administrator to replace the app from an official download."
			: "Move the entire Weavie folder to a writable location or ask an administrator to replace it from an official download.");

	internal static string ForQuitFailure(Exception failure) => failure is DesktopInstallBlockedException blocked
		? $"{blocked.Message}\n\n{DesktopUpdateStatus.ReleasePage}"
		: $"{failure.Message}\n\nClose any Weavie instances using this installation. Move the existing copy aside and unpack a fresh official download.\n{DesktopUpdateStatus.ReleasePage}";

	internal static string RestoreBackup(string destination, string backup) =>
		$"Close any Weavie instances using this installation and move any copy at '{destination}' aside. "
		+ $"Move the previous installation from '{backup}' back to '{destination}', or unpack a fresh official download there. "
		+ $"Ask an administrator if the destination requires it. {DesktopUpdateStatus.ReleasePage}";
}

internal sealed class DesktopInstallBlockedException(DesktopInstallRecovery recovery, Exception? cause)
	: IOException($"{DesktopInstallRecovery.BlockedMessage} at '{recovery.Destination}'. {recovery.Instructions}", cause) {
	internal DesktopInstallRecovery Recovery { get; } = recovery;
}
