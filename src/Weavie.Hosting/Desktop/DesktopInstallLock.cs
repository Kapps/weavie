using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Weavie.Core.FileSystem;

namespace Weavie.Hosting.Desktop;

/// <summary>Holds a shared app lease or an exclusive lease on a desktop installation.</summary>
internal sealed partial class DesktopInstallLock : IDisposable {
	private readonly IDisposable _installed;
	private readonly IDisposable? _replacement;

	private DesktopInstallLock(IDisposable installed, IDisposable? replacement) {
		_installed = installed;
		_replacement = replacement;
	}

	internal static DesktopInstallLock EnterApplication(string executable, DesktopInstallLayout layout) =>
		new(Enter(layout.FindInstalledRoot(executable), layout, exclusive: false), null);

	internal static (DesktopPackageIdentity? Package, DesktopInstallLock? Lease) OpenApplication(string executable) =>
		OpenApplication(executable, Version.Parse(HostCore.BuildNumber), RuntimeInformation.RuntimeIdentifier);

	internal static (DesktopPackageIdentity? Package, DesktopInstallLock? Lease) OpenApplication(string executable, Version version, string platform) {
		if (version.Revision == 0) {
			return (null, null);
		}
		var layout = new DesktopInstallLayout(platform);
		string root = layout.FindInstalledRoot(executable);
		var stampLease = Enter(root, layout, exclusive: false);
		try {
			using var stamp = SecureFile.OpenRegularRead(root, layout.StampPath);
			return (DesktopPackageIdentity.Read(stamp, version, layout.Platform), new(stampLease, null));
		} catch {
			stampLease.Dispose();
			throw;
		}
	}

	internal static DesktopInstallLock EnterReplacement(DesktopPreparedReplacement prepared) {
		var layout = prepared.Layout;
		var installed = Enter(prepared.InstalledRoot, layout, exclusive: true);
		try {
			return new(installed, Enter(prepared.ReplacementRoot, layout, exclusive: true));
		} catch {
			installed.Dispose();
			throw;
		}
	}

	internal static IDisposable EnterBackup(string root, DesktopInstallLayout layout) => Enter(root, layout, exclusive: true);

	public void Dispose() {
		_replacement?.Dispose();
		_installed.Dispose();
	}

	private static IDisposable Enter(string root, DesktopInstallLayout layout, bool exclusive) {
		DesktopInstallLayout.RequireOrdinary(new FileInfo(Path.Combine(root, layout.StampPath)));
		if (OperatingSystem.IsWindows()) {
			return DesktopWindowsInstallLease.Enter(root, exclusive);
		}
		var stamp = SecureFile.OpenRegularRead(root, layout.StampPath);
		try {
			const int shared = 1, exclusiveLock = 2, nonBlocking = 4;
			if (Flock(stamp.SafeFileHandle, (exclusive ? exclusiveLock : shared) | nonBlocking) == 0) {
				return stamp;
			}
			int error = Marshal.GetLastPInvokeError();
			bool busy = error == (OperatingSystem.IsMacOS() ? 35 : 11); // EWOULDBLOCK
			throw busy
				? new DesktopInstallationBusyException(root)
				: new IOException($"Cannot lock the desktop installation at '{root}'.", new Win32Exception(error));
		} catch {
			stamp.Dispose();
			throw;
		}
	}

	[LibraryImport("libc", EntryPoint = "flock", SetLastError = true)]
	private static partial int Flock(SafeFileHandle file, int operation);
}

internal sealed class DesktopInstallationBusyException(string root)
	: IOException($"Another Weavie process still owns the desktop installation at '{root}'. Close it and retry the update.");
