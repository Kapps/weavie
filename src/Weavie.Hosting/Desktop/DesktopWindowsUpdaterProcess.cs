using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;
using Weavie.Core.Processes;

namespace Weavie.Hosting.Desktop;

[SupportedOSPlatform("windows")]
internal static partial class DesktopWindowsUpdaterProcess {
	internal static Process Start(ProcessStartInfo start, WindowsJob appJob) {
		appJob.SetExplicitBreakaway(enabled: true);
		Process? helper = null;
		try {
			helper = Launch(start, appJob);
			return helper;
		} finally {
			try {
				appJob.SetExplicitBreakaway(enabled: false);
			} catch {
				helper?.Dispose();
				throw;
			}
		}
	}

	private static unsafe Process Launch(ProcessStartInfo start, WindowsJob appJob) {
		const uint breakaway = 0x01000000, noWindow = 0x08000000;
		if (start.ArgumentList is not [var pipe] || !DesktopInstallHandoff.IsPipeName(pipe) || !Path.IsPathFullyQualified(start.FileName)
			|| !Path.GetFileName(start.FileName).Equals(new DesktopInstallLayout("win-x64").HelperPath, StringComparison.OrdinalIgnoreCase)) {
			throw new InvalidDataException("Windows can only launch the staged desktop updater with its private handoff pipe.");
		}
		char[] command = $"\"{start.FileName}\" {pipe}\0".ToCharArray();
		var startup = new StartupInfo { Size = (uint)sizeof(StartupInfo) };
		ProcessInfo process;
		fixed (char* arguments = command) {
			if (!CreateProcess(start.FileName, arguments, 0, 0, false, breakaway | noWindow, 0, start.WorkingDirectory, ref startup, out process)) {
				throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not launch the desktop updater outside the Weavie process job.");
			}
		}
		using var processHandle = new SafeProcessHandle(process.Process, ownsHandle: true);
		using var threadHandle = new SafeWaitHandle(process.Thread, ownsHandle: true);
		if (appJob.Contains(processHandle.DangerousGetHandle())) {
			throw new IOException("The desktop updater cannot survive Weavie's process job shutdown.");
		}
		return Process.GetProcessById((int)process.Id);
	}

	[StructLayout(LayoutKind.Sequential)]
	private struct StartupInfo {
		internal uint Size;
		internal nint Reserved;
		internal nint Desktop;
		internal nint Title;
		internal uint X, Y, XSize, YSize, XCharacters, YCharacters, Fill, Flags;
		internal ushort ShowWindow, ReservedSize;
		internal nint ReservedBytes, StandardInput, StandardOutput, StandardError;
	}

	[StructLayout(LayoutKind.Sequential)]
	private struct ProcessInfo {
		internal nint Process, Thread;
		internal uint Id, ThreadId;
	}

	[LibraryImport("kernel32.dll", EntryPoint = "CreateProcessW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static unsafe partial bool CreateProcess(string executable, char* arguments, nint processAttributes, nint threadAttributes,
		[MarshalAs(UnmanagedType.Bool)] bool inheritHandles, uint flags, nint environment, string workingDirectory,
		ref StartupInfo startup, out ProcessInfo process);
}
