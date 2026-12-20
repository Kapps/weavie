using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Weavie.Hosting.Desktop;

/// <summary>Coordinates Windows installs without holding a filesystem handle inside either package tree.</summary>
[SupportedOSPlatform("windows")]
internal static partial class DesktopWindowsInstallLease {
	private const uint Synchronize = 0x100000;
	private const int FileNotFound = 2;
	private static readonly byte[] Security = LeaseSecurity();

	internal static unsafe SafeWaitHandle Enter(string root, bool exclusive) {
		string physical = PhysicalDirectory(root).ToUpperInvariant();
		string name = @"Global\Weavie.DesktopInstall." + Convert.ToHexStringLower(SHA256.HashData(Encoding.Unicode.GetBytes(physical)));
		fixed (byte* descriptor = Security) {
			var attributes = new SecurityAttributes { Size = sizeof(SecurityAttributes), Descriptor = descriptor };
			const uint mutexModifyState = 1;
			using var gate = CreateMutex(ref attributes, name + ".Gate", 0, Synchronize | mutexModifyState);
			if (gate.IsInvalid) {
				throw Error(root);
			}
			const uint waitObject = 0, waitAbandoned = 128, infinite = uint.MaxValue;
			if (WaitForSingleObject(gate, infinite) is not (waitObject or waitAbandoned)) {
				throw Error(root);
			}
			try {
				string applications = name + ".Applications";
				string updater = name + ".Updater";
				if (Exists(updater, root) || (exclusive && Exists(applications, root))) {
					throw new DesktopInstallationBusyException(root);
				}
				// Presence means at least one process holds a handle. Windows releases it even after a crash.
				var marker = CreateEvent(ref attributes, exclusive ? updater : applications, 0, Synchronize);
				if (marker.IsInvalid) {
					var failure = Error(root);
					marker.Dispose();
					throw failure;
				}
				return marker;
			} finally {
				ReleaseMutex(gate);
			}
		}
	}

	private static bool Exists(string name, string root) {
		using var marker = OpenEvent(Synchronize, 0, name);
		if (!marker.IsInvalid) {
			return true;
		}
		return Marshal.GetLastPInvokeError() == FileNotFound ? false : throw Error(root);
	}

	private static unsafe string PhysicalDirectory(string path) {
		const uint readAttributes = 0x80, ntVolumeName = 2;
		using var directory = OpenDirectory(path, readAttributes);
		if (directory.IsInvalid) {
			throw Error(path);
		}
		uint size = GetFinalPathNameByHandle(directory, null, 0, ntVolumeName);
		while (size > 0) {
			char[] buffer = new char[size];
			fixed (char* name = buffer) {
				uint length = GetFinalPathNameByHandle(directory, name, size, ntVolumeName);
				if (length > 0 && length < size) {
					return new string(name, 0, (int)length);
				}
				size = length;
			}
		}
		throw Error(path);
	}

	internal static void RequireRenameAccess(string path) {
		const uint delete = 0x10000;
		const int accessDenied = 5, writeProtected = 19, sharingViolation = 32;
		using var directory = OpenDirectory(path, delete);
		if (directory.IsInvalid) {
			int error = Marshal.GetLastPInvokeError();
			if (error is accessDenied or writeProtected) {
				throw new UnauthorizedAccessException($"Cannot replace the desktop installation at '{path}'.", new Win32Exception(error));
			}
			// A live app can hold the tree open. The helper attempts the move after it exits.
			if (error != sharingViolation) {
				throw Error(path);
			}
		}
	}

	private static SafeFileHandle OpenDirectory(string path, uint access) {
		const uint openExisting = 3, backupSemantics = 0x02000000;
		return OpenDirectory(DesktopDirectoryChanges.ExtendedWindowsPath(path), access,
			FileShare.ReadWrite | FileShare.Delete, 0, openExisting, backupSemantics, 0);
	}

	private static byte[] LeaseSecurity() {
		// Authenticated users and SYSTEM get synchronization and mutex release rights across login sessions.
		var descriptor = new RawSecurityDescriptor("D:(A;;0x100001;;;AU)(A;;0x100001;;;SY)");
		byte[] security = new byte[descriptor.BinaryLength];
		descriptor.GetBinaryForm(security, 0);
		return security;
	}

	private static IOException Error(string path) {
		var cause = new Win32Exception(Marshal.GetLastPInvokeError());
		return new IOException($"Could not coordinate the desktop installation at '{path}': {cause.Message}", cause);
	}

	[StructLayout(LayoutKind.Sequential)]
	private unsafe struct SecurityAttributes {
		internal int Size;
		internal byte* Descriptor;
		internal int Inherit;
	}

	[LibraryImport("kernel32.dll", EntryPoint = "CreateMutexExW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
	private static partial SafeWaitHandle CreateMutex(ref SecurityAttributes attributes, string name, uint flags, uint access);

	[LibraryImport("kernel32.dll", EntryPoint = "CreateEventExW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
	private static partial SafeWaitHandle CreateEvent(ref SecurityAttributes attributes, string name, uint flags, uint access);

	[LibraryImport("kernel32.dll", EntryPoint = "OpenEventW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
	private static partial SafeWaitHandle OpenEvent(uint access, int inherit, string name);

	[LibraryImport("kernel32.dll", SetLastError = true)]
	private static partial uint WaitForSingleObject(SafeWaitHandle handle, uint milliseconds);

	[LibraryImport("kernel32.dll")]
	private static partial int ReleaseMutex(SafeWaitHandle handle);

	[LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
	private static partial SafeFileHandle OpenDirectory(string path, uint access, FileShare share, nint attributes, uint creation, uint flags, nint template);

	[LibraryImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", SetLastError = true)]
	private static unsafe partial uint GetFinalPathNameByHandle(SafeFileHandle file, char* name, uint length, uint flags);
}
