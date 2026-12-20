using System.Security.Cryptography;
using Weavie.Core.FileSystem;

namespace Weavie.Hosting.Desktop;

internal static class DesktopInstallCleanup {
	internal static async Task RemoveAsync(DesktopPreparedReplacement prepared, DesktopBackupLocation location, CancellationToken ct) {
		var plan = prepared.Plan;
		var layout = prepared.Layout;
		string staging = prepared.StagingRoot;
		string backup = new DesktopInstallJournal(prepared).BackupPath(location);
		var current = await layout.InspectAsync(prepared.InstalledRoot, plan.Target, ct).ConfigureAwait(false);
		if (current.Fingerprint() != plan.ReplacementFingerprint) {
			throw new InvalidDataException("The installed update no longer matches the verified replacement.");
		}

		DesktopInstallLayout.RequireOrdinary(new DirectoryInfo(staging));
		string helper = Path.GetFileName(layout.HelperPath);
		string library = Path.GetFileName(DesktopInstallLayout.MacPtyLibrary);
		var copied = new Dictionary<string, string>(StringComparer.Ordinal) { [helper] = layout.HelperPath };
		if (layout.IsMac) {
			copied.Add(library, DesktopInstallLayout.MacPtyLibrary);
		}
		var ownedCopies = new List<string>();
		foreach (var entry in new DirectoryInfo(staging).EnumerateFileSystemInfos()) {
			DesktopInstallLayout.RequireOrdinary(entry);
			if (entry.FullName.Equals(backup, PathIdentity.Comparison) && entry is DirectoryInfo) {
				continue;
			}
			if (entry is not FileInfo || (entry.Name != DesktopInstallJournal.FileName && !copied.ContainsKey(entry.Name))) {
				throw new InvalidDataException($"Unexpected file in the desktop update staging area at '{entry.FullName}'.");
			}
			if (entry.Name != DesktopInstallJournal.FileName) {
				ownedCopies.Add(entry.Name);
			}
		}

		if (Directory.Exists(backup)) {
			DesktopInstallLayout.RequireOrdinary(new DirectoryInfo(backup));
			using (DesktopInstallLock.EnterBackup(backup, layout)) {
				var original = await layout.InspectAsync(backup, plan.Running, ct).ConfigureAwait(false);
				if (original.Fingerprint() != plan.InstalledFingerprint) {
					throw new InvalidDataException($"The previous desktop build at '{backup}' has changed.");
				}
				foreach (string name in ownedCopies) {
					using var file = SecureFile.OpenRegularRead(staging, name);
					string digest = Convert.ToHexStringLower(await SHA256.HashDataAsync(file, ct).ConfigureAwait(false));
					if (!original.Entries.Any(entry => entry.Name == copied[name] && entry.Sha256 == digest)) {
						throw new InvalidDataException($"The staged desktop updater component '{name}' has changed.");
					}
				}
				// Delete the helper copies first. Windows can still have the helper executable open briefly.
				foreach (string name in ownedCopies) {
					File.Delete(Path.Combine(staging, name));
				}
				RemoveOwnedTree(backup, original);
			}
		} else if (ownedCopies.Count != 0 || new DirectoryInfo(backup).LinkTarget is not null || File.Exists(backup)) {
			throw new InvalidDataException($"The previous desktop build at '{backup}' could not be verified.");
		}

		File.Delete(Path.Combine(staging, DesktopInstallJournal.FileName));
		Directory.Delete(staging);
		DesktopDirectoryChanges.FlushDirectory(Path.GetDirectoryName(staging)!);
	}

	private static void RemoveOwnedTree(string root, DesktopTreeSnapshot original) {
		foreach (var entry in original.Entries.Where(entry => entry.Directory)) {
			string path = Path.Combine(root, entry.Name);
			DesktopInstallLayout.RequireOrdinary(new DirectoryInfo(path));
			if (!OperatingSystem.IsWindows() && entry.Mode is { } mode && !mode.HasFlag(UnixFileMode.UserWrite)) {
				File.SetUnixFileMode(path, mode | UnixFileMode.UserWrite);
			}
		}
		foreach (var entry in original.Entries.Reverse()) {
			string path = Path.Combine(root, entry.Name);
			if (entry.Directory) {
				Directory.Delete(path);
			} else {
				File.Delete(path);
			}
		}
	}
}
