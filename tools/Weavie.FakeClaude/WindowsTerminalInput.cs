using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

[SupportedOSPlatform("windows")]
internal static class WindowsTerminalInput {
	private const int StandardInput = -10;
	private const uint LineInput = 2, EchoInput = 4, VirtualTerminalInput = 0x200;

	// A TUI receives the VT paste markers and embedded newlines directly from ConPTY.
	internal static void Enable() {
		nint input = GetStdHandle(StandardInput);
		if (!GetConsoleMode(input, out uint mode) || !SetConsoleMode(input, (mode | VirtualTerminalInput) & ~(LineInput | EchoInput)))
			throw new Win32Exception(Marshal.GetLastWin32Error());
	}

	[DllImport("kernel32", SetLastError = true)]
	private static extern nint GetStdHandle(int id);

	[DllImport("kernel32", SetLastError = true)]
	private static extern bool GetConsoleMode(nint handle, out uint mode);

	[DllImport("kernel32", SetLastError = true)]
	private static extern bool SetConsoleMode(nint handle, uint mode);
}
