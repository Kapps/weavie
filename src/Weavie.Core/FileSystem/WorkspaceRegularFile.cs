using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Weavie.Core.FileSystem;

// Workspace reads with link handling enforced on the opened file.
internal static partial class WorkspaceRegularFile {
	private static readonly UTF8Encoding PathEncoding = new(false, throwOnInvalidBytes: true);

	// Git lists a symlink as a change to the link itself. Never count bytes from its target.
	public static int CountTextLines(string path) {
		const uint genericRead = 0x80000000;
		const uint openReparsePoint = 0x00200000;
		using var handle = OperatingSystem.IsWindows()
			? CreateFileW(path, genericRead, FileShare.ReadWrite | FileShare.Delete, 0, FileMode.Open, openReparsePoint, 0)
			: OpenUnix(path, followLinks: false);
		if (handle.IsInvalid || OperatingSystem.IsWindows() && IsWindowsLink(handle, path)) return 0;

		using var stream = new FileStream(handle, FileAccess.Read, bufferSize: 1);
		return TextFileReader.CountLines(stream);
	}

	public static ReadOnlyMemory<byte>? ReadTextBytes(string root, string path) {
		string absolute = Path.GetFullPath(path, root);
		using var handle = OperatingSystem.IsWindows()
			? File.OpenHandle(absolute, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)
			: OpenUnix(absolute, followLinks: true);
		if (handle.IsInvalid) throw LastError(path);
		RequireRegularFileInside(root, path, handle);

		using var stream = new FileStream(handle, FileAccess.Read);
		return TextFileReader.ReadTextBytes(stream);
	}

	internal static void RequireRegularFileInside(string root, string path, SafeFileHandle handle) {
		const uint backupSemantics = 0x02000000;
		using var directory = OperatingSystem.IsWindows()
			? CreateFileW(root, 0, FileShare.ReadWrite | FileShare.Delete, 0, FileMode.Open, backupSemantics, 0)
			: OpenUnix(root, followLinks: true);
		if (directory.IsInvalid) throw LastError(root);
		string boundary = HandlePath(directory, root, directory: true);
		string resolved = HandlePath(handle, path, directory: false);
		if (!Path.IsPathFullyQualified(resolved) || !Path.IsPathFullyQualified(boundary) ||
			!PathBoundary.Contains(boundary, resolved, StringComparison.Ordinal)) {
			throw new IOException($"'{path}' isn't a file inside {root}.");
		}
	}

	private static SafeFileHandle OpenUnix(string path, bool followLinks) {
		// O_RDONLY | O_NONBLOCK | O_NOCTTY | O_CLOEXEC on Darwin and Linux respectively.
		int flags = OperatingSystem.IsMacOS() ? 0x4 | 0x20000 | 0x1000000 : 0x800 | 0x100 | 0x80000;
		if (!followLinks) {
			// O_NOFOLLOW differs between Darwin, Linux ARM and Linux x64.
			flags |= OperatingSystem.IsMacOS() ? 0x100
				: RuntimeInformation.ProcessArchitecture is Architecture.Arm64 or Architecture.Arm ? 0x8000 : 0x20000;
		}
		return new SafeFileHandle(open(path, flags), ownsHandle: true);
	}

	// Only name surrogates redirect a path. A cloud-backed text file can also have a reparse tag.
	private static unsafe bool IsWindowsLink(SafeFileHandle handle, string path) {
		const int fileAttributeTagInfo = 9;
		const uint nameSurrogate = 0x20000000;
		if (GetFileInformationByHandleEx(handle, fileAttributeTagInfo, out var info, sizeof(AttributeTagInfo)) == 0)
			throw LastError(path);
		return (info.Attributes & (uint)FileAttributes.ReparsePoint) != 0 && (info.ReparseTag & nameSurrogate) != 0;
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

	[StructLayout(LayoutKind.Sequential)]
	private struct AttributeTagInfo {
		public uint Attributes;
		public uint ReparseTag;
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
	private static partial int GetFileInformationByHandleEx(SafeFileHandle handle, int infoClass, out AttributeTagInfo info, int size);

	[LibraryImport("kernel32.dll", SetLastError = true)]
	private static unsafe partial uint GetFinalPathNameByHandleW(SafeFileHandle handle, char* data, uint size, uint flags);
}
