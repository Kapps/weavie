using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Weavie.Core.FileSystem;

/// <summary>Restores the extended attributes and resource fork stored alongside a Mac archive entry.</summary>
public static partial class MacFileMetadata {
	/// <summary>Applies an AppleDouble sidecar to an existing file or directory on macOS.</summary>
	public static void RestoreAppleDouble(string source, string destination) {
		if (!OperatingSystem.IsMacOS()) {
			throw new PlatformNotSupportedException("AppleDouble restoration requires macOS.");
		}
		const uint noFollow = (1 << 18) | (1 << 19);
		const uint unpack = 1 << 23;
		if (copyfile(source, destination, 0, noFollow | unpack) != 0) {
			throw new IOException($"Could not restore Mac archive metadata for '{destination}'.", new Win32Exception(Marshal.GetLastPInvokeError()));
		}
	}

	[LibraryImport("libc", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
	private static partial int copyfile(string from, string to, nint state, uint flags);
}
