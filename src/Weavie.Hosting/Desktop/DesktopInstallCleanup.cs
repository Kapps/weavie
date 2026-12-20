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
		if (replaced && (await layout.InspectAsync(prepared.InstalledRoot, plan.Target, ct).ConfigureAwait(false)).Fingerprint() != plan.ReplacementFingerprint) {
			throw new InvalidDataException("The desktop installation changed after the update was prepared.");
		}

		DesktopInstallLayout.RequireOrdinary(new DirectoryInfo(staging));
		string helper = Path.GetFileName(layout.HelperPath);
		string library = Path.GetFileName(DesktopInstallLayout.MacPtyLibrary);
		var ownedCopies = new List<(string Name, string Sha256)>();
		foreach (var entry in new DirectoryInfo(staging).EnumerateFileSystemInfos()) {
			DesktopInstallLayout.RequireOrdinary(entry);
			if (entry.FullName.Equals(retired, PathIdentity.Comparison) && entry is DirectoryInfo) {
				continue;
			}
			string? expected = entry.Name == helper ? plan.UpdaterComponents.HelperSha256
				: entry.Name == library ? plan.UpdaterComponents.MacPtySha256 : null;
			if (entry is not FileInfo || (entry.Name != DesktopInstallJournal.FileName && expected is null)) {
				throw new InvalidDataException($"Unexpected file in the desktop update staging area at '{entry.FullName}'.");
			}
			if (expected is not null) {
				ownedCopies.Add((entry.Name, expected));
			}
		}

		if (Directory.Exists(retired)) {
			DesktopInstallLayout.RequireOrdinary(new DirectoryInfo(retired));
			using (DesktopInstallLock.EnterBackup(retired, layout)) {
				var tree = await layout.InspectAsync(retired, replaced ? plan.Running : plan.Target, ct).ConfigureAwait(false);
				if (tree.Fingerprint() != (replaced ? plan.InstalledFingerprint : plan.ReplacementFingerprint)) {
					throw new InvalidDataException($"The retained desktop tree at '{retired}' has changed.");
				}
				foreach (var (name, expected) in ownedCopies) {
					using var file = SecureFile.OpenRegularRead(staging, name);
					string digest = Convert.ToHexStringLower(await SHA256.HashDataAsync(file, ct).ConfigureAwait(false));
					if (digest != expected) {
						throw new InvalidDataException($"The staged desktop updater component '{name}' has changed.");
					}
				}
				// Delete the helper copies first. Windows can still have the helper executable open briefly.
				foreach (var (name, _) in ownedCopies) {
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
