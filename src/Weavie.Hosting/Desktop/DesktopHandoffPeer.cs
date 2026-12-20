using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Weavie.Hosting.Desktop;

internal static partial class DesktopHandoffPeer {
	// Keep the updater alive when the quitting app owns the controlling terminal.
	internal static void DetachFromTerminal() {
		if (CreateSession() < 0) {
			throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not detach the desktop updater from the terminal.");
		}
	}

	[LibraryImport("libc", EntryPoint = "setsid", SetLastError = true)]
	private static partial int CreateSession();

	internal static string? LinuxLiveProcessStart(int pid) {
		string stat;
		try {
			stat = File.ReadAllText($"/proc/{pid}/stat");
		} catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) {
			return null;
		}
		int nameEnd = stat.LastIndexOf(") ", StringComparison.Ordinal);
		if (nameEnd >= 0) {
			// Fields after the command start at state (3). Start time (22) identifies PID reuse.
			string[] fields = stat[(nameEnd + 2)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
			if (fields.Length > 19) {
				return fields[0] is "Z" or "X" ? null : fields[19];
			}
		}
		throw new IOException("Could not read the quitting desktop process state.");
	}

	internal static async Task WaitForExitAsync(Process parent, string? linuxStart, CancellationToken ct) {
		if (linuxStart is null) {
			await parent.WaitForExitAsync(ct).ConfigureAwait(false);
			return;
		}
		// A terminated Linux process can remain in the process table until its own parent reaps it.
		while (LinuxLiveProcessStart(parent.Id) == linuxStart) {
			await Task.Delay(TimeSpan.FromMilliseconds(50), ct).ConfigureAwait(false);
		}
		ct.ThrowIfCancellationRequested();
	}

	internal static int ProcessId(PipeStream pipe, bool serverPeer) {
		var handle = pipe.SafePipeHandle;
		int pid;
		if (OperatingSystem.IsWindows()) {
			int success = serverPeer ? GetNamedPipeServerProcessId(handle, out pid) : GetNamedPipeClientProcessId(handle, out pid);
			if (success != 0 && pid > 0) {
				return pid;
			}
		} else if (OperatingSystem.IsMacOS()) {
			const int solLocal = 0, localPeerPid = 2;
			uint size = sizeof(int);
			if (GetPeerPid(handle, solLocal, localPeerPid, out pid, ref size) == 0 && size == sizeof(int) && pid > 0) {
				return pid;
			}
		} else if (OperatingSystem.IsLinux()) {
			const int solSocket = 1, soPeerCred = 17;
			uint size = 3 * sizeof(int);
			if (GetPeerCredentials(handle, solSocket, soPeerCred, out var credentials, ref size) == 0
				&& size == 3 * sizeof(int) && credentials.Pid > 0) {
				return credentials.Pid;
			}
		}
		throw new IOException("Could not identify the desktop updater pipe peer.", new Win32Exception(Marshal.GetLastPInvokeError()));
	}

	[StructLayout(LayoutKind.Sequential)]
	private struct Credentials {
		internal int Pid;
		internal uint Uid;
		internal uint Gid;
	}

	[LibraryImport("kernel32.dll", SetLastError = true)]
	private static partial int GetNamedPipeServerProcessId(SafePipeHandle pipe, out int pid);

	[LibraryImport("kernel32.dll", SetLastError = true)]
	private static partial int GetNamedPipeClientProcessId(SafePipeHandle pipe, out int pid);

	[LibraryImport("libc", EntryPoint = "getsockopt", SetLastError = true)]
	private static partial int GetPeerPid(SafePipeHandle socket, int level, int option, out int pid, ref uint length);

	[LibraryImport("libc", EntryPoint = "getsockopt", SetLastError = true)]
	private static partial int GetPeerCredentials(SafePipeHandle socket, int level, int option, out Credentials user, ref uint length);
}
