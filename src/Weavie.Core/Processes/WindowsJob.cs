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
	private const uint JobObjectLimitBreakawayOk = 0x800;

	private nint _handle;

	private WindowsJob(nint handle) {
		_handle = handle;
	}

	/// <summary>Creates a job; throws <see cref="Win32Exception"/> when Windows refuses.</summary>
	public static WindowsJob Create() {
		nint job = CreateJobObjectW(0, null);
		if (job == 0) throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not create a job object.");
		var result = new WindowsJob(job);
		try {
			result.SetExplicitBreakaway(enabled: false);
		} catch {
			result.Dispose();
			throw;
		}
		return result;
	}

	/// <summary>Controls explicit child breakaway while keeping kill-on-close active.</summary>
	public void SetExplicitBreakaway(bool enabled) {
		uint limits = JobObjectLimitKillOnJobClose | (enabled ? JobObjectLimitBreakawayOk : 0);
		var info = new ExtendedLimitInformation { BasicLimitInformation = new BasicLimitInformation { LimitFlags = limits } };
		if (!SetInformationJobObject(_handle, JobObjectExtendedLimitInformation, ref info, (uint)Marshal.SizeOf<ExtendedLimitInformation>())) {
			throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not configure the kill-on-close job.");
		}
	}

	/// <summary>Checks membership in this job, including when the process is in a nested job.</summary>
	public bool Contains(nint processHandle) {
		if (!IsProcessInJob(processHandle, _handle, out bool member)) {
			throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not check process job membership.");
		}
		return member;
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
		nint hJob, int jobObjectInformationClass, ref ExtendedLimitInformation lpJobObjectInformation, uint cbJobObjectInformationLength);

	[LibraryImport("kernel32.dll", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static partial bool IsProcessInJob(nint processHandle, nint jobHandle, [MarshalAs(UnmanagedType.Bool)] out bool member);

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
