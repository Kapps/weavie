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

		await downloaded.Release.Evidence.RevalidateAsync(downloaded.Release, ct).ConfigureAwait(false);
		var before = await layout.InspectAsync(installed, running, ct).ConfigureAwait(false);
		var components = new DesktopUpdaterComponents(ComponentHash(layout.HelperPath), layout.IsMac ? ComponentHash(DesktopInstallLayout.MacPtyLibrary) : null);
		string? team = layout.IsMac ? await DesktopMacBundle.VerifySignerAsync(installed, ct).ConfigureAwait(false) : null;
		string cacheDirectory = Path.GetDirectoryName(downloaded.Path)!;
		DesktopInstallLayout.RequireOrdinary(new FileInfo(downloaded.Path));
		using var archive = SecureFile.OpenRegularRead(cacheDirectory, downloaded.Path);
		await VerifyArchiveAsync(archive, downloaded.Release.Archive, ct).ConfigureAwait(false);

		var stagingId = Guid.NewGuid();
		string staging = DesktopReplacementPlan.StagingPath(installed, stagingId);
		CreatePrivateStaging(staging, installed, layout);
		try {
			var extraction = new DesktopReplacementArchive(staging, layout, () => availableBytes(destination));
			string replacement = await extraction.ExtractAsync(archive, ct).ConfigureAwait(false);
			await VerifyArchiveAsync(archive, downloaded.Release.Archive, ct).ConfigureAwait(false);
			var after = await layout.InspectAsync(replacement, release, ct).ConfigureAwait(false);
			if (team is not null) {
				await DesktopPreparedReplacement.VerifyMacAsync(replacement, team, ct).ConfigureAwait(false);
			}
			await DesktopPreparedReplacement.RequireUnchangedAsync(layout, installed, running, before, ct).ConfigureAwait(false);
			var plan = new DesktopReplacementPlan(stagingId, running, release, before.Fingerprint(), after.Fingerprint(), team) {
				UpdaterComponents = components,
			};
			return new DesktopPreparedReplacement(layout, installed, plan, new DesktopPreparedSource(downloaded, before));
		} catch {
			DesktopPreparedReplacement.DeleteStaging(staging);
			throw;
		}

		string ComponentHash(string path) => before.Entries.Single(entry => entry.Name == path).Sha256
			?? throw new InvalidDataException($"The installed updater component '{path}' is missing its digest.");
	}

	internal static void CheckDestination(string executable, DesktopPackageIdentity running) {
		var layout = new DesktopInstallLayout(running.Platform);
		var (installed, _) = ResolveDestination(executable, layout);
		string probe = DesktopReplacementPlan.StagingPath(installed, Guid.NewGuid());
		CreatePrivateStaging(probe, installed, layout);
		Directory.Delete(probe);
	}

	private static (string Installed, DriveInfo Drive) ResolveDestination(string executable, DesktopInstallLayout layout) {
		string installed = layout.FindInstalledRoot(executable);
		var drive = FindDrive(Path.GetDirectoryName(installed)!);
		if (!string.Equals(FindDrive(installed).Name, drive.Name, PathIdentity.Comparison)) {
			throw Blocked(installed, layout, cause: null);
		}
		if (OperatingSystem.IsWindows()) {
			try {
				DesktopWindowsInstallLease.RequireRenameAccess(installed);
			} catch (UnauthorizedAccessException ex) {
				throw Blocked(installed, layout, ex);
			}
		}
		return (installed, drive);
	}

	private static DriveInfo FindDrive(string path) =>
		DriveInfo.GetDrives().Where(drive => PathBoundary.Contains(drive.Name, path, PathIdentity.Comparison))
			.MaxBy(drive => drive.Name.Length) ?? throw new IOException($"Cannot identify the destination filesystem for '{path}'.");

	private static DesktopInstallBlockedException Blocked(string installed, DesktopInstallLayout layout, Exception? cause) =>
		new(DesktopInstallRecovery.ForProtectedLocation(installed, layout), cause);

	private static void CreatePrivateStaging(string path, string installed, DesktopInstallLayout layout) {
		try {
			CreatePrivateStaging(path);
		} catch (Exception ex) when (ex is UnauthorizedAccessException || IsReadOnlyVolume(ex)) {
			throw Blocked(installed, layout, ex);
		}
	}

	private static bool IsReadOnlyVolume(Exception failure) {
		const int windowsWriteProtected = unchecked((int)0x80070013), unixReadOnlyFileSystem = 30;
		return failure is IOException && failure.HResult == (OperatingSystem.IsWindows() ? windowsWriteProtected : unixReadOnlyFileSystem);
	}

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

/// <summary>Owns private staging and the snapshots that must still match before either tree can be used.</summary>
internal sealed class DesktopPreparedReplacement(DesktopInstallLayout layout, string installed, DesktopReplacementPlan plan,
	DesktopPreparedSource? source) : IDisposable {
	private bool _disposed;
	private bool _ownsStaging = source is not null;

	internal DesktopInstallLayout Layout => layout;
	internal DesktopReplacementPlan Plan => plan;
	internal string InstalledRoot => installed;
	internal string StagingRoot => DesktopReplacementPlan.StagingPath(installed, plan.StagingId);
	internal string ReplacementRoot => Path.Combine(StagingRoot, layout.ArchiveRoot);

	internal bool Matches(DesktopInstallDecision decision) => source?.Archive == decision.Archive;

	internal void RelinquishStaging() => _ownsStaging = false;

	internal async Task<string> StageHelperAsync(CancellationToken ct) {
		ObjectDisposedException.ThrowIf(_disposed, this);
		DesktopInstallLayout.RequireOrdinary(new DirectoryInfo(StagingRoot));
		if (layout.IsMac) {
			await CopyVerifiedAsync(DesktopInstallLayout.MacPtyLibrary, ct).ConfigureAwait(false);
		}
		return await CopyVerifiedAsync(layout.HelperPath, ct).ConfigureAwait(false);
	}

	private async Task<string> CopyVerifiedAsync(string relative, CancellationToken ct) {
		var entry = source?.Installed.Entries.SingleOrDefault(entry => entry.Name == relative && !entry.Directory)
			?? throw new InvalidDataException($"The running package is missing the owned updater component '{relative}'.");
		string path = Path.Combine(StagingRoot, Path.GetFileName(relative));
		using var input = SecureFile.OpenRegularRead(InstalledRoot, relative);
		using var output = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
		await input.CopyToAsync(output, ct).ConfigureAwait(false);
		output.Position = 0;
		if (Convert.ToHexStringLower(await SHA256.HashDataAsync(output, ct).ConfigureAwait(false)) != entry.Sha256) {
			throw new InvalidDataException($"The installed updater component changed: '{relative}'.");
		}
		if (!OperatingSystem.IsWindows() && entry.Mode is { } mode) {
			File.SetUnixFileMode(path, mode & (UnixFileMode.UserRead | UnixFileMode.UserExecute));
		}
		return path;
	}

	internal async Task RevalidateAsync(CancellationToken ct) {
		ObjectDisposedException.ThrowIf(_disposed, this);
		DesktopInstallLayout.RequireOrdinary(new DirectoryInfo(StagingRoot));
		await RequireFingerprintAsync(ReplacementRoot, plan.Target, plan.ReplacementFingerprint, ct).ConfigureAwait(false);
		if (plan.MacTeam is { } macTeam) {
			if (await DesktopMacBundle.VerifySignerAsync(InstalledRoot, ct).ConfigureAwait(false) != macTeam) {
				throw new InvalidDataException("The installed Mac desktop app was signed by a different Developer ID team.");
			}
			await VerifyMacAsync(ReplacementRoot, macTeam, ct).ConfigureAwait(false);
		}
		await RequireFingerprintAsync(InstalledRoot, plan.Running, plan.InstalledFingerprint, ct).ConfigureAwait(false);
	}

	private async Task RequireFingerprintAsync(string root, DesktopPackageIdentity identity, string fingerprint, CancellationToken ct) {
		if ((await layout.InspectAsync(root, identity, ct).ConfigureAwait(false)).Fingerprint() != fingerprint) {
			throw new InvalidDataException($"The desktop tree changed during update preparation: '{root}'.");
		}
	}

	public void Dispose() {
		if (!_disposed) {
			if (_ownsStaging) {
				DeleteStaging(StagingRoot);
			}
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

internal sealed record DesktopPreparedSource(DesktopDownloadedArchive Archive, DesktopTreeSnapshot Installed);
