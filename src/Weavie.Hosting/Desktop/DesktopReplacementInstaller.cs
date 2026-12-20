namespace Weavie.Hosting.Desktop;

/// <summary>Replaces both package trees as units while the authorized handoff owns their leases.</summary>
internal sealed class DesktopReplacementInstaller(IDesktopDirectoryChanges changes) {
	internal DesktopReplacementInstaller() : this(new DesktopDirectoryChanges()) { }

	internal DesktopInstallOutcome Apply(DesktopAuthorizedInstall install) {
		var prepared = install.Prepared;
		var journal = new DesktopInstallJournal(prepared);
		string installed = prepared.InstalledRoot;
		string replacement = prepared.ReplacementRoot;
		journal.Record(DesktopInstallState.Installing, DesktopBackupLocation.StagedTree, detail: null, first: true);
		prepared.RelinquishStaging();
		bool exchanged;
		try {
			exchanged = changes.TryExchange(installed, replacement);
		} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
			return journal.Record(DesktopInstallState.Failed, DesktopBackupLocation.StagedTree, ex.Message, first: false);
		}
		if (exchanged) {
			return journal.Record(DesktopInstallState.AwaitingStartup, DesktopBackupLocation.StagedTree, detail: null, first: false);
		}

		journal.Record(DesktopInstallState.Installing, DesktopBackupLocation.Sibling, detail: null, first: false);
		string backup = journal.BackupPath(DesktopBackupLocation.Sibling);
		try {
			changes.Move(installed, backup);
		} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
			return journal.Record(DesktopInstallState.Failed, DesktopBackupLocation.Sibling, ex.Message, first: false);
		}
		try {
			DesktopDirectoryChanges.FlushDirectory(journal.InstallParent);
			changes.Move(replacement, installed);
		} catch (Exception failure) when (failure is IOException or UnauthorizedAccessException) {
			try {
				changes.Move(backup, installed);
			} catch (Exception recovery) when (recovery is IOException or UnauthorizedAccessException) {
				string detail = $"Could not install the update. {failure.Message} Could not restore the previous build. {recovery.Message}"
					+ $" {DesktopInstallRecovery.RestoreBackup(installed, backup)}";
				return journal.Record(DesktopInstallState.RecoveryRequired, DesktopBackupLocation.Sibling, detail, first: false);
			}
			return journal.Record(DesktopInstallState.Restored, DesktopBackupLocation.Sibling,
				$"Weavie restored the previous build after installation failed. {failure.Message}", first: false);
		}
		return journal.Record(DesktopInstallState.AwaitingStartup, DesktopBackupLocation.Sibling, detail: null, first: false);
	}
}
