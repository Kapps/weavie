using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using Weavie.Core.FileSystem;

namespace Weavie.Hosting.Desktop;

/// <summary>Prepares the verified archive beside the running install without modifying that install.</summary>
internal sealed class DesktopReplacementPreparer(Func<DriveInfo, long> availableBytes) {
	internal DesktopReplacementPreparer() : this(drive => drive.AvailableFreeSpace) { }

	internal async Task<DesktopPreparedReplacement> PrepareAsync(string executable, DesktopPackageIdentity running,
		DesktopDownloadedArchive downloaded, CancellationToken ct) {
		ct.ThrowIfCancellationRequested();
		var release = downloaded.Release.Identity;
		if (release.Platform != running.Platform || release.Build <= running.Build) {
			throw new InvalidDataException("The desktop update is not a newer build for this platform.");
		}

		var layout = new DesktopInstallLayout(running.Platform);
		var (installed, destination) = ResolveDestination(executable, layout);
		string parent = Path.GetDirectoryName(installed)!;

		var before = await layout.InspectAsync(installed, running, ct).ConfigureAwait(false);
		string? team = layout.IsMac ? await DesktopMacBundle.VerifySignerAsync(installed, ct).ConfigureAwait(false) : null;
		string cacheDirectory = Path.GetDirectoryName(downloaded.Path)!;
		DesktopInstallLayout.RequireOrdinary(new FileInfo(downloaded.Path));
		using var archive = SecureFile.OpenRegularRead(cacheDirectory, downloaded.Path);
		await VerifyArchiveAsync(archive, downloaded.Release.Archive, ct).ConfigureAwait(false);

		string staging = Path.Combine(parent, $".weavie-update-{Guid.NewGuid():N}");
		CreatePrivateStaging(staging);
		try {
			var extraction = new DesktopReplacementArchive(staging, layout, () => availableBytes(destination));
			string replacement = await extraction.ExtractAsync(archive, ct).ConfigureAwait(false);
			await VerifyArchiveAsync(archive, downloaded.Release.Archive, ct).ConfigureAwait(false);
			var after = await layout.InspectAsync(replacement, release, ct).ConfigureAwait(false);
			if (team is not null) {
				await DesktopPreparedReplacement.VerifyMacAsync(replacement, team, ct).ConfigureAwait(false);
			}
			await DesktopPreparedReplacement.RequireUnchangedAsync(layout, installed, running, before, ct).ConfigureAwait(false);
			return new DesktopPreparedReplacement(layout, staging, new DesktopPreparedTree(installed, running, before),
				new DesktopPreparedTree(replacement, release, after), team);
		} catch {
			DesktopPreparedReplacement.DeleteStaging(staging);
			throw;
		}
	}

	internal static void CheckDestination(string executable, DesktopPackageIdentity running) {
		var (installed, _) = ResolveDestination(executable, new DesktopInstallLayout(running.Platform));
		string probe = Path.Combine(Path.GetDirectoryName(installed)!, $".weavie-update-{Guid.NewGuid():N}");
		CreatePrivateStaging(probe);
		Directory.Delete(probe);
	}

	private static (string Installed, DriveInfo Drive) ResolveDestination(string executable, DesktopInstallLayout layout) {
		string installed = layout.FindInstalledRoot(executable);
		var drive = FindDrive(Path.GetDirectoryName(installed)!);
		if (!string.Equals(FindDrive(installed).Name, drive.Name, PathIdentity.Comparison)) {
			throw new IOException("The desktop installation is a mount point. Move it to a writable folder to update.");
		}
		return (installed, drive);
	}

	private static DriveInfo FindDrive(string path) =>
		DriveInfo.GetDrives().Where(drive => PathBoundary.Contains(drive.Name, path, PathIdentity.Comparison))
			.MaxBy(drive => drive.Name.Length) ?? throw new IOException($"Cannot identify the destination filesystem for '{path}'.");

	private static void CreatePrivateStaging(string path) {
		if (OperatingSystem.IsWindows()) {
			using var identity = WindowsIdentity.GetCurrent();
			var user = identity.User ?? throw new IOException("Cannot identify the owner of the desktop update staging area.");
			var security = new DirectorySecurity();
			security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
			security.SetOwner(user);
			security.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl,
				InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
			new DirectoryInfo(path).Create(security);
		} else {
			const UnixFileMode ownerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
			Directory.CreateDirectory(path, ownerOnly);
		}
		DesktopInstallLayout.RequireOrdinary(new DirectoryInfo(path));
	}

	private static async Task VerifyArchiveAsync(FileStream input, DesktopReleaseArchive expected, CancellationToken ct) {
		input.Position = 0;
		if (input.Length != expected.Size
			|| Convert.ToHexStringLower(await SHA256.HashDataAsync(input, ct).ConfigureAwait(false)) != expected.Sha256) {
			throw new InvalidDataException("The cached desktop archive changed after verification.");
		}
		input.Position = 0;
	}
}

internal sealed record DesktopPreparedTree(string Path, DesktopPackageIdentity Identity, DesktopTreeSnapshot Snapshot);

/// <summary>Owns private staging and the snapshots that must still match before either tree can be used.</summary>
internal sealed class DesktopPreparedReplacement(DesktopInstallLayout layout, string staging, DesktopPreparedTree installed,
	DesktopPreparedTree replacement, string? macTeam) : IDisposable {
	private bool _disposed;

	internal string InstalledRoot => installed.Path;
	internal string ReplacementRoot => replacement.Path;

	internal async Task RevalidateAsync(CancellationToken ct) {
		ObjectDisposedException.ThrowIf(_disposed, this);
		DesktopInstallLayout.RequireOrdinary(new DirectoryInfo(staging));
		await RequireUnchangedAsync(layout, replacement.Path, replacement.Identity, replacement.Snapshot, ct).ConfigureAwait(false);
		if (macTeam is not null) {
			await VerifyMacAsync(replacement.Path, macTeam, ct).ConfigureAwait(false);
		}
		await RequireUnchangedAsync(layout, installed.Path, installed.Identity, installed.Snapshot, ct).ConfigureAwait(false);
	}

	public void Dispose() {
		if (!_disposed) {
			DeleteStaging(staging);
			_disposed = true;
		}
	}

	internal static void DeleteStaging(string path) {
		var directory = new DirectoryInfo(path);
		if (directory.LinkTarget is not null) {
			throw new IOException("The private desktop staging directory was replaced by a link.");
		}
		if (directory.Exists) {
			DesktopInstallLayout.RequireOrdinary(directory);
			if (!OperatingSystem.IsWindows()) {
				AllowRemovingDirectories(directory);
			}
			directory.Delete(recursive: true);
		}
	}

	[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
	private static void AllowRemovingDirectories(DirectoryInfo directory) {
		var mode = File.GetUnixFileMode(directory.FullName);
		var writable = mode | UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
		if (mode != writable) {
			File.SetUnixFileMode(directory.FullName, writable);
		}
		foreach (var child in directory.EnumerateDirectories()) {
			if (!child.Attributes.HasFlag(FileAttributes.ReparsePoint)) {
				AllowRemovingDirectories(child);
			}
		}
	}

	internal static async Task RequireUnchangedAsync(DesktopInstallLayout layout, string path, DesktopPackageIdentity identity,
		DesktopTreeSnapshot expected, CancellationToken ct) {
		if (!expected.Matches(await layout.InspectAsync(path, identity, ct).ConfigureAwait(false))) {
			throw new InvalidDataException($"The desktop tree changed during update preparation: '{path}'.");
		}
	}

	internal static async Task VerifyMacAsync(string replacement, string expectedTeam, CancellationToken ct) {
		if (await DesktopMacBundle.VerifySignerAsync(replacement, ct).ConfigureAwait(false) != expectedTeam) {
			throw new InvalidDataException("The replacement Mac desktop app was signed by a different Developer ID team.");
		}
		await DesktopMacBundle.VerifyDistributionAsync(replacement, ct).ConfigureAwait(false);
	}
}
