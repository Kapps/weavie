using System.ComponentModel;
using System.Diagnostics;
using Weavie.Core.Processes;
using Weavie.Hosting.Desktop;

try {
	if (args is not [var pipe] || Environment.ProcessPath is not { } executable) {
		throw new InvalidDataException("The desktop updater requires exactly one private handoff pipe.");
	}
	if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()) {
		DesktopHandoffPeer.DetachFromTerminal();
	}
	DesktopInstallOutcome outcome;
	DesktopPreparedReplacement prepared;
	string? relaunchDirectory;
	using (var install = await DesktopInstallHandoff.ReceiveAsync(pipe, executable, DesktopInstallReceipts.ForUser(), CancellationToken.None)) {
		outcome = new DesktopReplacementInstaller().Apply(install);
		prepared = install.Prepared;
		relaunchDirectory = install.RelaunchDirectory;
	}
	if (outcome.Detail is { } detail) {
		Console.Error.WriteLine(detail);
	}
	if (outcome.State == DesktopInstallState.AwaitingStartup && relaunchDirectory is not null) {
		try {
			if (prepared.Layout.IsMac) {
				var opened = await ProcessCapture.RunAsync(new ProcessCaptureRequest {
					FileName = "/usr/bin/open",
					Arguments = ["-n", prepared.InstalledRoot],
				}, CancellationToken.None);
				if (opened.ExitCode != 0) {
					throw new IOException($"Could not reopen Weavie. {opened.StdErr.Trim()}", opened.StartFailure);
				}
			} else {
				string desktop = prepared.Layout.ExecutablePath(prepared.InstalledRoot);
				using var launched = Process.Start(new ProcessStartInfo(desktop) {
					UseShellExecute = false,
					WorkingDirectory = relaunchDirectory,
				}) ?? throw new IOException("Could not reopen Weavie.");
			}
		} catch (Exception ex) when (ex is IOException or Win32Exception) {
			var journal = new DesktopInstallJournal(prepared);
			journal.Record(outcome.State, outcome.Backup,
				$"The update was installed. Weavie could not reopen. {ex.Message} "
				+ DesktopInstallRecovery.RestoreBackup(prepared.InstalledRoot, journal.BackupPath(outcome.Backup)), first: false);
			throw;
		}
	}
	return outcome.State == DesktopInstallState.AwaitingStartup ? 0 : 1;
} catch (Exception ex) {
	Console.Error.WriteLine(ex.Message);
	return 1;
}
