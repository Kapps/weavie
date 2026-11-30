using System.ComponentModel;
using System.Runtime.InteropServices;

/// <summary>Puts the fake's terminal in the input mode real claude runs in: raw keys and bracketed paste.</summary>
internal static partial class RawConsole {
	private const int StdInputHandle = -10;
	private const uint EnableVirtualTerminalInput = 0x0200;

	/// <summary>
	/// Asks for bracketed paste and, on Windows, swaps the console's cooked line mode for VT input: otherwise
	/// ConPTY consumes a paste's <c>ESC[200~</c> markers and its newlines before the fake reads them.
	/// </summary>
	public static void Enter() {
		if (OperatingSystem.IsWindows() && !SetConsoleMode(GetStdHandle(StdInputHandle), EnableVirtualTerminalInput)) {
			throw new Win32Exception(Marshal.GetLastPInvokeError());
		}

		Console.Out.Write("\x1b[?2004h");
		Console.Out.Flush();
	}

	[LibraryImport("kernel32.dll", SetLastError = true)]
	private static partial nint GetStdHandle(int nStdHandle);

	[LibraryImport("kernel32.dll", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static partial bool SetConsoleMode(nint hConsoleHandle, uint dwMode);
}
