using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using static Weavie.Core.Terminal.NativeMethods;

namespace Weavie.Core.Processes;

public sealed partial class OwnedProcess {
	private static OwnedProcess StartUnix(ProcessStartInfo info, Lead lead) {
		string command = info.FileName;
		string directory = Path.Combine(System.Environment.CurrentDirectory, info.WorkingDirectory);
		if (command.Contains('/', StringComparison.Ordinal)) {
			return StartUnixCommand(info, Path.Combine(directory, command), lead);
		}
		Win32Exception? denied = null;
		if (command.Length != 0 && info.Environment.TryGetValue("PATH", out string? path) && path is not null) {
			foreach (string entry in path.Split(':')) {
				string candidate = Path.Combine(directory, entry, command);
				try {
					return StartUnixCommand(info, candidate, lead);
				} catch (Win32Exception ex) when (ex.NativeErrorCode is 2 or 13 or 20) {
					if (ex.NativeErrorCode == 13) denied = ex;
				}
			}
		}
		throw denied ?? new Win32Exception(2, $"Could not start '{command}': executable not found on the child PATH.");
	}

	// Both .NET and posix_spawnp otherwise search the parent PATH instead of the supplied child environment.
	private static OwnedProcess StartUnixCommand(ProcessStartInfo info, string command, Lead lead) {
		string original = info.FileName;
		try {
			info.FileName = command;
			return OperatingSystem.IsMacOS()
				? StartMac(info, lead)
				: lead != Lead.None ? StartLinuxLeader(info, lead)
				: new OwnedProcess(Process.Start(info) ?? throw new IOException($"Could not start '{command}'."));
		} finally {
			info.FileName = original;
		}
	}

	// A natively spawned child: every macOS child, and a Linux group leader. Its exit is observed before it is reaped,
	// so a group that ends with it is ended while its id still names that group. A leader's output is a pipe stream, whose
	// pending read its disposal or a cancellation ends.
	private OwnedProcess(int pid, int input, int output, int error, ProcessStartInfo info, Lead lead) {
		Id = pid;
		_group = lead == Lead.EndsWithIt;
		if (lead != Lead.Outlives) Release();
		bool stream = lead != Lead.None;
		StandardInput = new StreamWriter(OpenPipe(input, FileAccess.Write), info.StandardInputEncoding ?? new UTF8Encoding(false)) { AutoFlush = true };
		StandardOutput = new StreamReader(stream ? OpenReadPipe(output) : OpenPipe(output, FileAccess.Read), info.StandardOutputEncoding ?? Encoding.UTF8);
		StandardError = new StreamReader(stream ? OpenReadPipe(error) : OpenPipe(error, FileAccess.Read), info.StandardErrorEncoding ?? Encoding.UTF8);
		if (!info.RedirectStandardInput) StandardInput.Close();
		new Thread(WaitNative) { IsBackground = true, Name = $"weavie-process-{pid}" }.Start();
	}

	private static FileStream OpenPipe(int fd, FileAccess access) =>
		new(new SafeFileHandle(fd, ownsHandle: true), access);

	private static AnonymousPipeClientStream OpenReadPipe(int fd) =>
		new(PipeDirection.In, new SafePipeHandle(fd, ownsHandle: true));

	/// <summary>Reads what a Unix <see cref="StartLeader"/> child's output already holds, without waiting for more; 0 when that is nothing.</summary>
	internal static unsafe int ReadAvailable(Stream output, byte[] buffer) {
		int fd = (int)((PipeStream)output).SafePipeHandle.DangerousGetHandle();
		var pipe = new PollDescriptor { FileDescriptor = fd, Events = POLLIN };
		nint result;
		do { result = poll(&pipe, 1, 0); } while (result < 0 && Marshal.GetLastPInvokeError() == EINTR);
		if (result > 0) result = read(fd, buffer, (nuint)buffer.Length);
		return result < 0 ? throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not read a child's output.") : (int)result;
	}

	private void WaitNative() {
		int rc = OperatingSystem.IsMacOS() ? weavie_process_wait(Id) : WaitLinux(Id);
		_ended.TrySetResult();
		_released.Task.Wait();
		lock (_gate) {
			int code = 0;
			if (rc == 0) {
				if (_group) EndGroupLocked();
				rc = OperatingSystem.IsMacOS() ? weavie_process_reap(Id, out code) : ReapLinux(Id, out code);
			}
			if (rc == 0) _exit.TrySetResult(code);
			else _exit.TrySetException(new Win32Exception(-rc, $"Could not reap child {Id}."));
		}
	}

	// A session, not just a group: a background group keeps the host's terminal, and an interactive shell stops itself there.
	private static unsafe OwnedProcess StartLinuxLeader(ProcessStartInfo info, Lead lead) {
		if (info.Arguments.Length != 0) {
			throw new ArgumentException("Owned children use ArgumentList, not an unparsed argument string.", nameof(info));
		}
		int* pipes = stackalloc int[6] { -1, -1, -1, -1, -1, -1 };
		nint actions = Marshal.AllocHGlobal(SpawnObjectSize);
		nint attr = Marshal.AllocHGlobal(SpawnObjectSize);
		bool started = false;
		try {
			for (int i = 0; i < 6; i += 2) {
				if (pipe2(pipes + i, O_CLOEXEC) != 0) throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not create a pipe for a child.");
			}
			new Span<byte>((void*)actions, SpawnObjectSize).Clear();
			new Span<byte>((void*)attr, SpawnObjectSize).Clear();
			posix_spawn_file_actions_init(actions);
			posix_spawnattr_init(attr);
			try {
				posix_spawn_file_actions_adddup2(actions, pipes[0], 0);
				posix_spawn_file_actions_adddup2(actions, pipes[3], 1);
				posix_spawn_file_actions_adddup2(actions, pipes[5], 2);
				if (!string.IsNullOrEmpty(info.WorkingDirectory)) posix_spawn_file_actions_addchdir_np(actions, info.WorkingDirectory);
				sigemptyset(out var none);
				posix_spawnattr_setsigmask(attr, ref none);
				// .NET ignores SIGPIPE, and an ignored signal survives exec; the child gets every default back.
				sigfillset(out var all);
				posix_spawnattr_setsigdefault(attr, ref all);
				posix_spawnattr_setflags(attr, (short)(POSIX_SPAWN_SETSID | POSIX_SPAWN_SETSIGMASK | POSIX_SPAWN_SETSIGDEF));
				using var argv = new NativeUtf8Array([info.FileName, .. info.ArgumentList]);
				using var envp = new NativeUtf8Array(EnvironmentBlock(info));
				int rc = posix_spawn(out int pid, info.FileName, actions, attr, argv.Pointer, envp.Pointer);
				if (rc != 0) throw new Win32Exception(rc, $"Could not start '{info.FileName}': {Marshal.GetPInvokeErrorMessage(rc)}.");
				started = true;
				return new OwnedProcess(pid, pipes[1], pipes[2], pipes[4], info, lead);
			} finally {
				posix_spawn_file_actions_destroy(actions);
				posix_spawnattr_destroy(attr);
			}
		} finally {
			Marshal.FreeHGlobal(actions);
			Marshal.FreeHGlobal(attr);
			for (int i = 0; i < 6; i++) {
				bool parentEnd = i is 1 or 2 or 4;
				if (pipes[i] >= 0 && !(started && parentEnd)) close(pipes[i]);
			}
		}
	}

	private static IEnumerable<string> EnvironmentBlock(ProcessStartInfo info) =>
		info.Environment.Where(pair => pair.Value is not null).Select(pair => $"{pair.Key}={pair.Value}");

	private static unsafe int WaitLinux(int pid) {
		byte* info = stackalloc byte[128];
		int result;
		do { result = waitid(P_PID, (uint)pid, info, WEXITED | WNOWAIT); }
		while (result < 0 && Marshal.GetLastPInvokeError() == EINTR);
		return result < 0 ? -Marshal.GetLastPInvokeError() : 0;
	}

	private static int ReapLinux(int pid, out int code) {
		int status, result;
		do { result = waitpid(pid, out status, 0); } while (result < 0 && Marshal.GetLastPInvokeError() == EINTR);
		code = 0;
		if (result < 0) return -Marshal.GetLastPInvokeError();
		int signal = status & 0x7f;
		code = signal == 0 ? (status >> 8) & 0xff : 128 + signal;
		return 0;
	}
}
