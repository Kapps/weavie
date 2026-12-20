using System.Security.Cryptography;
using Weavie.Core.FileSystem;

namespace Weavie.Hosting.Desktop;

internal static class DesktopInstallCleanup {
	internal static Task RemoveAsync(DesktopPreparedReplacement prepared, DesktopBackupLocation location, CancellationToken ct) =>
		RemoveAsync(prepared, new DesktopInstallJournal(prepared).BackupPath(location), replaced: true, ct);

	internal static Task RemoveUnusedAsync(DesktopPreparedReplacement prepared, CancellationToken ct) =>
		RemoveAsync(prepared, prepared.ReplacementRoot, replaced: false, ct);

	private static async Task RemoveAsync(DesktopPreparedReplacement prepared, string retired, bool replaced, CancellationToken ct) {
		var plan = prepared.Plan;
		var layout = prepared.Layout;
		string staging = prepared.StagingRoot;
		var current = await layout.InspectAsync(prepared.InstalledRoot, replaced ? plan.Target : plan.Running, ct).ConfigureAwait(false);
		if (current.Fingerprint() != (replaced ? plan.ReplacementFingerprint : plan.InstalledFingerprint)) {
			throw new InvalidDataException("The desktop installation changed after the update was prepared.");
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
			if (entry.FullName.Equals(retired, PathIdentity.Comparison) && entry is DirectoryInfo) {
				continue;
			}
			if (entry is not FileInfo || (entry.Name != DesktopInstallJournal.FileName && !copied.ContainsKey(entry.Name))) {
				throw new InvalidDataException($"Unexpected file in the desktop update staging area at '{entry.FullName}'.");
			}
			if (entry.Name != DesktopInstallJournal.FileName) {
				ownedCopies.Add(entry.Name);
			}
		}

		if (Directory.Exists(retired)) {
			DesktopInstallLayout.RequireOrdinary(new DirectoryInfo(retired));
			using (DesktopInstallLock.EnterBackup(retired, layout)) {
				var tree = await layout.InspectAsync(retired, replaced ? plan.Running : plan.Target, ct).ConfigureAwait(false);
				if (tree.Fingerprint() != (replaced ? plan.InstalledFingerprint : plan.ReplacementFingerprint)) {
					throw new InvalidDataException($"The retained desktop tree at '{retired}' has changed.");
				}
				foreach (string name in ownedCopies) {
					using var file = SecureFile.OpenRegularRead(staging, name);
					string digest = Convert.ToHexStringLower(await SHA256.HashDataAsync(file, ct).ConfigureAwait(false));
					var original = replaced ? tree : current;
					if (!original.Entries.Any(entry => entry.Name == copied[name] && entry.Sha256 == digest)) {
						throw new InvalidDataException($"The staged desktop updater component '{name}' has changed.");
					}
				}
				// Delete the helper copies first. Windows can still have the helper executable open briefly.
				foreach (string name in ownedCopies) {
					File.Delete(Path.Combine(staging, name));
				}
				RemoveOwnedTree(retired, tree);
			}
		} else if (ownedCopies.Count != 0 || new DirectoryInfo(retired).LinkTarget is not null || File.Exists(retired)) {
			throw new InvalidDataException($"The retained desktop tree at '{retired}' could not be verified.");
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
