using System.ComponentModel;
using System.IO.Pipes;
using System.Runtime.InteropServices;

namespace Weavie.Core.Processes;

/// <summary>Whether a pipe's read end holds bytes not yet read, asked without reading them.</summary>
internal static partial class PipeProbe {
	private const short PollIn = 1;
	private const int ErrorBrokenPipe = 109;

	/// <summary>True when <paramref name="pipe"/> holds unread bytes; a pipe with no writers left and nothing in it holds none.</summary>
	public static bool HasUnread(Stream pipe) {
		SafeHandle handle = pipe switch {
			FileStream file => file.SafeFileHandle,
			PipeStream stream => stream.SafePipeHandle,
			_ => throw new ArgumentException($"A child's output stream is a {pipe.GetType().Name}, not a pipe.", nameof(pipe)),
		};
		return OperatingSystem.IsWindows() ? HasUnreadWindows(handle.DangerousGetHandle()) : HasUnreadUnix((int)handle.DangerousGetHandle());
	}

	private static unsafe bool HasUnreadUnix(int fd) {
		var probe = new PollFd { Fd = fd, Events = PollIn };
		int ready;
		do { ready = poll(&probe, 1, 0); } while (ready < 0 && Marshal.GetLastPInvokeError() == 4);
		if (ready < 0) throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not poll a child's output pipe.");
		return (probe.Revents & PollIn) != 0;
	}

	private static bool HasUnreadWindows(nint handle) {
		if (PeekNamedPipe(handle, 0, 0, 0, out uint available, 0)) return available > 0;
		int error = Marshal.GetLastWin32Error();
		return error == ErrorBrokenPipe ? false : throw new Win32Exception(error, "Could not peek at a child's output pipe.");
	}

	[StructLayout(LayoutKind.Sequential)]
	private struct PollFd {
		public int Fd;
		public short Events;
		public short Revents;
	}

	[LibraryImport("libc", SetLastError = true)]
	private static unsafe partial int poll(PollFd* fds, nuint count, int timeout);

	[LibraryImport("kernel32.dll", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static partial bool PeekNamedPipe(nint pipe, nint buffer, uint size, nint read, out uint available, nint left);
}
