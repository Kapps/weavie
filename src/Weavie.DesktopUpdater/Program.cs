using System.ComponentModel;
using System.Diagnostics;
using Weavie.Hosting.Desktop;

try {
	if (args is not [var pipe] || Environment.ProcessPath is not { } executable) {
		throw new InvalidDataException("The desktop updater requires exactly one private handoff pipe.");
	}
	if (OperatingSystem.IsLinux()) {
		DesktopHandoffPeer.DetachFromTerminal();
	}
	DesktopInstallOutcome outcome;
	DesktopPreparedReplacement prepared;
	string? relaunchDirectory;
	using (var install = await DesktopInstallHandoff.ReceiveAsync(pipe, executable, CancellationToken.None)) {
		outcome = new DesktopReplacementInstaller().Apply(install);
		prepared = install.Prepared;
		relaunchDirectory = install.RelaunchDirectory;
	}
	if (outcome.Detail is { } detail) {
		Console.Error.WriteLine(detail);
	}
	if ((OperatingSystem.IsWindows() || OperatingSystem.IsLinux())
		&& outcome.State == DesktopInstallState.AwaitingStartup && relaunchDirectory is not null) {
		try {
			string desktop = prepared.Layout.ExecutablePath(prepared.InstalledRoot);
			using var launched = Process.Start(new ProcessStartInfo(desktop) {
				UseShellExecute = false,
				WorkingDirectory = relaunchDirectory,
			}) ?? throw new IOException("Could not reopen Weavie.");
		} catch (Exception ex) when (ex is IOException or Win32Exception) {
			new DesktopInstallJournal(prepared).Record(outcome.State, outcome.Backup,
				$"The update was installed, but Weavie could not reopen. {ex.Message}", first: false);
			throw;
		}
	}
	return outcome.State == DesktopInstallState.AwaitingStartup ? 0 : 1;
} catch (Exception ex) {
	Console.Error.WriteLine(ex.Message);
	return 1;
}
