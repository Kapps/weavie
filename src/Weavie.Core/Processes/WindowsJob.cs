using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Weavie.Core.Processes;

/// <summary>
/// A kill-on-close Windows Job Object: every process assigned to it, and every child they start, is terminated when the
/// job is terminated or its last handle closes.
/// </summary>
public sealed partial class WindowsJob : IDisposable {
	// SetInformationJobObject class for JOBOBJECT_EXTENDED_LIMIT_INFORMATION.
	private const int JobObjectExtendedLimitInformation = 9;

	// JOBOBJECT_BASIC_LIMIT_INFORMATION.LimitFlags: kill every process in the job when its last handle closes.
	private const uint JobObjectLimitKillOnJobClose = 0x2000;

	// Same flags: processes started by the job's members stay out of it.
	private const uint JobObjectLimitSilentBreakawayOk = 0x1000;

	private nint _handle;

	private WindowsJob(nint handle) {
		_handle = handle;
	}

	/// <summary>Creates a job; throws <see cref="Win32Exception"/> when Windows refuses.</summary>
	public static WindowsJob Create() {
		nint job = CreateJobObjectW(0, null);
		if (job == 0) throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not create a job object.");
		try {
			SetLimits(job, JobObjectLimitKillOnJobClose);
		} catch {
			CloseHandle(job);
			throw;
		}
		return new WindowsJob(job);
	}

	/// <summary>Keeps processes started from now on out of the job, so they outlive it. Current members still die with it.</summary>
	public void ReleaseNewProcesses() => SetLimits(_handle, JobObjectLimitKillOnJobClose | JobObjectLimitSilentBreakawayOk);

	private static void SetLimits(nint job, uint flags) {
		var info = new ExtendedLimitInformation { BasicLimitInformation = new BasicLimitInformation { LimitFlags = flags } };
		int size = Marshal.SizeOf<ExtendedLimitInformation>();
		nint buffer = Marshal.AllocHGlobal(size);
		try {
			Marshal.StructureToPtr(info, buffer, fDeleteOld: false);
			if (!SetInformationJobObject(job, JobObjectExtendedLimitInformation, buffer, (uint)size)) {
				throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not set a job object's limits.");
			}
		} finally {
			Marshal.FreeHGlobal(buffer);
		}
	}

	/// <summary>Assigns the process <paramref name="processHandle"/> to the job; throws <see cref="Win32Exception"/> when Windows refuses.</summary>
	public void Assign(nint processHandle) {
		if (!AssignProcessToJobObject(_handle, processHandle)) {
			throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not assign a process to its job object.");
		}
	}

	/// <summary>Assigns the current process, so every child it starts inherits the job.</summary>
	public void AssignCurrentProcess() => Assign(GetCurrentProcess());

	/// <summary>Terminates every process in the job.</summary>
	public void Terminate() {
		if (_handle != 0) TerminateJobObject(_handle, 1);
	}

	/// <summary>Closes the job handle, which terminates whatever is still in it.</summary>
	public void Dispose() {
		if (_handle == 0) return;
		CloseHandle(_handle);
		_handle = 0;
	}

	[StructLayout(LayoutKind.Sequential)]
	private struct BasicLimitInformation {
		public long PerProcessUserTimeLimit;
		public long PerJobUserTimeLimit;
		public uint LimitFlags;
		public nuint MinimumWorkingSetSize;
		public nuint MaximumWorkingSetSize;
		public uint ActiveProcessLimit;
		public nuint Affinity;
		public uint PriorityClass;
		public uint SchedulingClass;
	}

	[StructLayout(LayoutKind.Sequential)]
	private struct IoCounters {
		public ulong ReadOperationCount;
		public ulong WriteOperationCount;
		public ulong OtherOperationCount;
		public ulong ReadTransferCount;
		public ulong WriteTransferCount;
		public ulong OtherTransferCount;
	}

	[StructLayout(LayoutKind.Sequential)]
	private struct ExtendedLimitInformation {
		public BasicLimitInformation BasicLimitInformation;
		public IoCounters IoInfo;
		public nuint ProcessMemoryLimit;
		public nuint JobMemoryLimit;
		public nuint PeakProcessMemoryUsed;
		public nuint PeakJobMemoryUsed;
	}

	[LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
	private static partial nint CreateJobObjectW(nint lpJobAttributes, string? lpName);

	[LibraryImport("kernel32.dll", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static partial bool SetInformationJobObject(
		nint hJob, int jobObjectInformationClass, nint lpJobObjectInformation, uint cbJobObjectInformationLength);

	[LibraryImport("kernel32.dll", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static partial bool AssignProcessToJobObject(nint hJob, nint hProcess);

	[LibraryImport("kernel32.dll", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static partial bool TerminateJobObject(nint hJob, uint uExitCode);

	[LibraryImport("kernel32.dll")]
	private static partial nint GetCurrentProcess();

	[LibraryImport("kernel32.dll", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static partial bool CloseHandle(nint hObject);
}
