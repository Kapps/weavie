using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Win32.SafeHandles;

namespace Weavie.Hosting.Desktop;

internal interface IDesktopDirectoryChanges {
	bool TryExchange(string first, string second);
	void Move(string source, string destination);
}

internal sealed partial class DesktopDirectoryChanges : IDesktopDirectoryChanges {
	private const int CurrentDirectory = -100;

	public bool TryExchange(string first, string second) {
		if (OperatingSystem.IsWindows()) {
			return false;
		}
		const uint exchange = 2;
		bool mac = OperatingSystem.IsMacOS();
		if ((mac ? RenameDarwin(first, second, exchange) : RenameLinux(CurrentDirectory, first, CurrentDirectory, second, exchange)) == 0) {
			return true;
		}
		int error = Marshal.GetLastPInvokeError();
		if (mac ? error is 45 or 102 : error is 22 or 38 or 95) {
			return false;
		}
		throw Error("exchange", first, second, error);
	}

	public void Move(string source, string destination) {
		if (OperatingSystem.IsWindows()) {
			MoveWindows(source, destination, overwrite: false);
			return;
		}
		const uint darwinExclusive = 4, linuxNoReplace = 1;
		int result = OperatingSystem.IsMacOS()
			? RenameDarwin(source, destination, darwinExclusive)
			: RenameLinux(CurrentDirectory, source, CurrentDirectory, destination, linuxNoReplace);
		if (result != 0) {
			throw Error("move", source, destination, Marshal.GetLastPInvokeError());
		}
	}

	internal static void PublishRecord<T>(string destination, T record, JsonTypeInfo<T> type, bool overwrite) {
		string directory = Path.GetDirectoryName(destination)!;
		string temporary = Path.Combine(directory, $".record-{Guid.NewGuid():N}.tmp");
		using var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
		try {
			using (file) {
				JsonSerializer.Serialize(file, record, type);
				file.Flush(flushToDisk: true);
			}
			if (OperatingSystem.IsWindows()) {
				MoveWindows(temporary, destination, overwrite);
			} else {
				File.Move(temporary, destination, overwrite);
			}
		} finally {
			File.Delete(temporary);
		}
		FlushDirectory(directory);
	}

	internal static void FlushDirectory(string path) {
		if (OperatingSystem.IsWindows()) {
			return;
		}
		const int linuxDirectory = 0x10000, linuxCloseOnExec = 0x80000;
		const int macDirectory = 0x100000, macCloseOnExec = 0x1000000, fullSync = 51;
		bool mac = OperatingSystem.IsMacOS();
		using var handle = Open(path, mac ? macDirectory | macCloseOnExec : linuxDirectory | linuxCloseOnExec);
		if (handle.IsInvalid || (mac ? Fcntl(handle, fullSync) : Fsync(handle)) != 0) {
			var cause = new Win32Exception(Marshal.GetLastPInvokeError());
			throw new IOException($"Could not sync desktop update directory '{path}': {cause.Message}", cause);
		}
	}

	private static void MoveWindows(string source, string destination, bool overwrite) {
		const uint replaceExisting = 1, writeThrough = 8;
		if (MoveFileEx(ExtendedWindowsPath(source), ExtendedWindowsPath(destination), writeThrough | (overwrite ? replaceExisting : 0)) == 0) {
			throw Error("move", source, destination, Marshal.GetLastPInvokeError());
		}
	}

	internal static string ExtendedWindowsPath(string path) =>
		path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path
		: path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path[2..]
		: @"\\?\" + path;

	private static IOException Error(string operation, string source, string destination, int error) {
		var cause = new Win32Exception(error);
		return new IOException($"Could not {operation} '{source}' to '{destination}': {cause.Message}", cause);
	}

	[LibraryImport("libc", EntryPoint = "renameat2", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
	private static partial int RenameLinux(int sourceDirectory, string source, int destinationDirectory, string destination, uint flags);

	[LibraryImport("libc", EntryPoint = "renamex_np", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
	private static partial int RenameDarwin(string source, string destination, uint flags);

	[LibraryImport("kernel32.dll", EntryPoint = "MoveFileExW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
	private static partial int MoveFileEx(string source, string destination, uint flags);

	[LibraryImport("libc", EntryPoint = "open", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
	private static partial SafeFileHandle Open(string path, int flags);

	[LibraryImport("libc", EntryPoint = "fsync", SetLastError = true)]
	private static partial int Fsync(SafeFileHandle file);

	[LibraryImport("libc", EntryPoint = "fcntl", SetLastError = true)]
	private static partial int Fcntl(SafeFileHandle file, int command);
}
