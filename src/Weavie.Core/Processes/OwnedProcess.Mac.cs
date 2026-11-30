using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Weavie.Core.Processes;

public sealed partial class OwnedProcess {
	private static OwnedProcess StartMac(ProcessStartInfo info, bool group, bool endsWithLeader) {
		if (info.Arguments.Length != 0) {
			throw new ArgumentException("Owned children use ArgumentList, not an unparsed argument string.", nameof(info));
		}
		using var argv = new NativeUtf8Array([info.FileName, .. info.ArgumentList]);
		using var envp = new NativeUtf8Array(EnvironmentBlock(info));
		int rc = weavie_process_spawn(info.FileName, argv.Pointer, envp.Pointer, info.WorkingDirectory,
			out int input, out int output, out int error, out int pid);
		if (rc != 0) throw new Win32Exception(-rc, $"Could not start '{info.FileName}' (errno {-rc}).");
		return new OwnedProcess(pid, input, output, error, info, group, endsWithLeader);
	}

	private static int WaitMac(int pid) => weavie_process_wait(pid);

	private static int ReapMac(int pid, out int code) => weavie_process_reap(pid, out code);

	[LibraryImport("libweavie_pty", StringMarshalling = StringMarshalling.Utf8)]
	private static partial int weavie_process_spawn(string path, nint argv, nint envp, string cwd,
		out int input, out int output, out int error, out int pid);
	[LibraryImport("libweavie_pty")]
	private static partial int weavie_process_wait(int pid);
	[LibraryImport("libweavie_pty")]
	private static partial int weavie_process_reap(int pid, out int code);
}
