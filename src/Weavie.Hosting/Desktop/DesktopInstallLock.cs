using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Weavie.Core.FileSystem;

namespace Weavie.Hosting.Desktop;

/// <summary>Holds a shared app lease or an exclusive install lease on the physical package stamp.</summary>
internal sealed partial class DesktopInstallLock : IDisposable {
	private readonly FileStream _installed;
	private readonly FileStream? _replacement;

	private DesktopInstallLock(FileStream installed, FileStream? replacement) {
		_installed = installed;
		_replacement = replacement;
	}

	internal static DesktopInstallLock EnterApplication(string executable, DesktopInstallLayout layout) =>
		new(LockStamp(layout.FindInstalledRoot(executable), layout, exclusive: false), null);

	internal static DesktopInstallLock EnterReplacement(DesktopPreparedReplacement prepared) {
		var layout = prepared.Layout;
		var installed = LockStamp(prepared.InstalledRoot, layout, exclusive: true);
		try {
			return new(installed, LockStamp(prepared.ReplacementRoot, layout, exclusive: true));
		} catch {
			installed.Dispose();
			throw;
		}
	}

	public void Dispose() {
		_replacement?.Dispose();
		_installed.Dispose();
	}

	private static FileStream LockStamp(string root, DesktopInstallLayout layout, bool exclusive) {
		DesktopInstallLayout.RequireOrdinary(new FileInfo(Path.Combine(root, layout.StampPath)));
		var stamp = SecureFile.OpenRegularRead(root, layout.StampPath);
		try {
			int error;
			bool busy;
			if (OperatingSystem.IsWindows()) {
				// Lock a byte beyond the stamp so inventory checks can still read its contents.
				var position = new Overlapped { Offset = 1 << 30 };
				const uint failImmediately = 1, exclusiveLock = 2;
				if (LockFileEx(stamp.SafeFileHandle, failImmediately | (exclusive ? exclusiveLock : 0), 0, 1, 0, ref position) != 0) {
					return stamp;
				}
				error = Marshal.GetLastPInvokeError();
				busy = error == 33; // ERROR_LOCK_VIOLATION
			} else {
				const int shared = 1, exclusiveLock = 2, nonBlocking = 4;
				if (Flock(stamp.SafeFileHandle, (exclusive ? exclusiveLock : shared) | nonBlocking) == 0) {
					return stamp;
				}
				error = Marshal.GetLastPInvokeError();
				busy = error == (OperatingSystem.IsMacOS() ? 35 : 11); // EWOULDBLOCK
			}
			throw busy
				? new DesktopInstallationBusyException(root)
				: new IOException($"Cannot lock the desktop installation at '{root}'.", new Win32Exception(error));
		} catch {
			stamp.Dispose();
			throw;
		}
	}

	[StructLayout(LayoutKind.Sequential)]
	private struct Overlapped {
		internal nint Internal;
		internal nint InternalHigh;
		internal uint Offset;
		internal uint OffsetHigh;
		internal nint EventHandle;
	}

	[LibraryImport("kernel32.dll", SetLastError = true)]
	private static partial int LockFileEx(SafeFileHandle file, uint flags, uint reserved, uint byteCount, uint byteCountHigh,
		ref Overlapped overlapped);

	[LibraryImport("libc", EntryPoint = "flock", SetLastError = true)]
	private static partial int Flock(SafeFileHandle file, int operation);
}

internal sealed class DesktopInstallationBusyException(string root)
	: IOException($"Another Weavie process still owns the desktop installation at '{root}'. Close it and retry the update.");
