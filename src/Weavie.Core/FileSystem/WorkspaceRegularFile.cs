using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Weavie.Core.FileSystem;

// Read only after the kernel identifies the opened file as a regular file beneath the worktree.
internal static partial class WorkspaceRegularFile {
	private static readonly UTF8Encoding PathEncoding = new(false, throwOnInvalidBytes: true);

	public static ReadOnlyMemory<byte>? ReadTextBytes(string root, string path) {
		using var stream = OpenRead(root, path);
		return TextFileReader.ReadTextBytes(stream);
	}

	internal static FileStream OpenRead(string root, string path) {
		string absolute = Path.GetFullPath(path, root);
		var handle = OperatingSystem.IsWindows()
			? File.OpenHandle(absolute, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)
			: OpenUnix(absolute);
		try {
			RequireRegularFileInside(root, path, handle);
			return new FileStream(handle, FileAccess.Read);
		} catch {
			handle.Dispose();
			throw;
		}
	}

	internal static void RequireRegularFileInside(string root, string path, SafeFileHandle handle) {
		const uint backupSemantics = 0x02000000;
		using var directory = OperatingSystem.IsWindows()
			? CreateFileW(root, 0, FileShare.ReadWrite | FileShare.Delete, 0, FileMode.Open, backupSemantics, 0)
			: OpenUnix(root);
		if (directory.IsInvalid) throw LastError(root);
		string boundary = HandlePath(directory, root, directory: true);
		string resolved = HandlePath(handle, path, directory: false);
		if (!Path.IsPathFullyQualified(resolved) || !Path.IsPathFullyQualified(boundary) ||
			!PathBoundary.Contains(boundary, resolved, StringComparison.Ordinal)) {
			throw new IOException($"'{path}' isn't a file inside {root}.");
		}
	}

	private static SafeFileHandle OpenUnix(string path) {
		// O_RDONLY | O_NONBLOCK | O_NOCTTY | O_CLOEXEC on Darwin and Linux respectively.
		int flags = OperatingSystem.IsMacOS() ? 0x4 | 0x20000 | 0x1000000 : 0x800 | 0x100 | 0x80000;
		int fd = open(path, flags);
		if (fd < 0) throw LastError(path);
		return new SafeFileHandle(fd, ownsHandle: true);
	}

	private static string HandlePath(SafeFileHandle handle, string path, bool directory) {
		if (OperatingSystem.IsWindows()) {
			const uint disk = 1;
			if (GetFileType(handle) != disk || File.GetAttributes(handle).HasFlag(FileAttributes.Directory) != directory) throw NotRegular(path);
			return WindowsPath(handle, path);
		}
		if (OperatingSystem.IsMacOS()) {
			byte[] buffer = new byte[1024]; // Darwin MAXPATHLEN
			int result = weavie_file_path(handle, buffer, buffer.Length, directory ? 1 : 0);
			if (result < 0) throw LastError(path);
			if (result > 0) throw NotRegular(path);
			return PathEncoding.GetString(buffer.AsSpan(0, Array.IndexOf(buffer, (byte)0)));
		}
		const int emptyPath = 0x1000;
		const uint type = 1;
		if (statx(handle, "", emptyPath, type, out var stat) < 0) throw LastError(path);
		int expected = directory ? 0x4000 : 0x8000; // S_IFDIR or S_IFREG
		if ((stat.Mask & type) == 0 || (stat.Mode & 0xf000) != expected) throw NotRegular(path);
		string link = $"/proc/self/fd/{handle.DangerousGetHandle()}";
		for (int size = 256; ; size = checked(size * 2)) {
			byte[] buffer = new byte[size];
			nint length = readlink(link, buffer, (nuint)size);
			if (length < 0) throw LastError(path);
			if (length < size) return PathEncoding.GetString(buffer, 0, (int)length);
		}
	}

	private static unsafe string WindowsPath(SafeFileHandle handle, string path) {
		uint size = GetFinalPathNameByHandleW(handle, null, 0, 0);
		while (size != 0) {
			char[] buffer = new char[size];
			fixed (char* data = buffer) {
				uint length = GetFinalPathNameByHandleW(handle, data, size, 0);
				if (length > 0 && length < size) return new string(data, 0, (int)length);
				size = length;
			}
		}
		throw LastError(path);
	}

	private static IOException NotRegular(string path) => new($"'{path}' isn't a regular file.");

	private static IOException LastError(string path) => new($"Could not read '{path}': {new Win32Exception(Marshal.GetLastPInvokeError()).Message}");

	// Linux statx has the same 256-byte layout on all architectures.
	[StructLayout(LayoutKind.Explicit, Size = 256)]
	private struct Statx {
		[FieldOffset(0)] public uint Mask;
		[FieldOffset(28)] public ushort Mode;
	}

	[LibraryImport("libc", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
	private static partial int open(string path, int flags);

	[LibraryImport("libc", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
	private static partial int statx(SafeFileHandle fd, string path, int flags, uint mask, out Statx stat);

	[LibraryImport("libc", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
	private static partial nint readlink(string path, [Out] byte[] buffer, nuint size);

	[LibraryImport("libweavie_pty", SetLastError = true)]
	private static partial int weavie_file_path(SafeFileHandle fd, [Out] byte[] buffer, int size, int directory);

	[LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
	private static partial SafeFileHandle CreateFileW(string path, uint access, FileShare share, nint security, FileMode mode, uint flags, nint template);

	[LibraryImport("kernel32.dll")]
	private static partial uint GetFileType(SafeFileHandle handle);

	[LibraryImport("kernel32.dll", SetLastError = true)]
	private static unsafe partial uint GetFinalPathNameByHandleW(SafeFileHandle handle, char* data, uint size, uint flags);
}
