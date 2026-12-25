namespace Weavie.Hosting.Desktop;

/// <summary>Recognizes a file another process has locked, which .NET reports as a plain <see cref="IOException"/>.</summary>
internal static class FileLock {
	// How that reads on Windows, Linux and macOS.
	private static readonly int[] HeldErrors = [unchecked((int)0x80070020), 11, 35];

	public static bool IsHeldElsewhere(IOException error) => HeldErrors.Contains(error.HResult);
}
