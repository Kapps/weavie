using System.Security.Cryptography;
using System.Text;
using Weavie.Core.FileSystem;

namespace Weavie.Hosting.Desktop;

/// <summary>Serializes cache publication and pruning across processes. Network and hash work take no cache mutex.</summary>
internal sealed class DesktopArchiveCache(string directory) {
	internal FileStream? Open(string path) => WithGate(() => OpenShared(path));

	internal FileStream OpenPartial(string path, FileStreamOptions options) => WithGate(() => new FileStream(path, options));

	internal void DiscardPartial(string path) => WithGate(() => {
		File.Delete(path);
		return true;
	});

	internal FileStream Publish(FileStream partial, string destination) => WithGate(() => {
		partial.Dispose();
		var entry = new FileInfo(destination);
		RejectLink(entry);
		if (!entry.Exists || IsUnleased(entry)) {
			File.Move(partial.Name, destination, overwrite: true);
		}
		return OpenShared(destination) ?? throw new IOException("The desktop archive disappeared during publication.");
	});

	internal void Prune() => WithGate(() => {
		foreach (var entry in new DirectoryInfo(directory).EnumerateFiles()) {
			if (!IsOwnedCacheName(entry) || entry.LinkTarget is not null || entry.Attributes.HasFlag(FileAttributes.ReparsePoint)) {
				continue;
			}
			if (IsUnleased(entry)) {
				entry.Delete();
			}
		}
		return true;
	});

	private static bool IsOwnedCacheName(FileInfo entry) {
		string name = Path.GetFileNameWithoutExtension(entry.Name);
		return entry.Extension switch {
			".archive" => DesktopReleaseManifest.IsHash(name, 64),
			".part" => DesktopReleaseManifest.IsHash(name, 32),
			_ => false,
		};
	}

	private static bool IsUnleased(FileInfo entry) {
		try {
			using var claim = new FileStream(entry.FullName, FileMode.Open, FileAccess.Read, FileShare.None);
			return true;
		} catch (IOException error) when (IsBusy(error) || error is FileNotFoundException) {
			return false;
		}
	}

	private static bool IsBusy(IOException error) => error.HResult is unchecked((int)0x80070020) or 11 or 35;

	private static FileStream? OpenShared(string path) {
		var entry = new FileInfo(path);
		RejectLink(entry);
		return entry.Exists ? new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
			65536, FileOptions.Asynchronous | FileOptions.SequentialScan) : null;
	}

	private T WithGate<T>(Func<T> action) {
		string path = PhysicalPath.Resolve(directory);
		string key = OperatingSystem.IsWindows() ? path.ToUpperInvariant() : path;
		string hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
		using var mutex = new Mutex(false, $"Weavie.DesktopArchive.{hash}");
		try {
			mutex.WaitOne();
		} catch (AbandonedMutexException) {
			// The abandoned mutex now belongs to this thread.
		}
		try {
			return action();
		} finally {
			mutex.ReleaseMutex();
		}
	}

	internal static void RejectLink(FileSystemInfo entry) {
		if (entry.LinkTarget is not null || entry.Exists && entry.Attributes.HasFlag(FileAttributes.ReparsePoint)) {
			throw new IOException($"Desktop archive cache path '{entry.FullName}' is a filesystem link.");
		}
	}
}
