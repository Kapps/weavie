namespace Weavie.Core.Processes;

/// <summary>The platform shell that runs a user's command text: <c>cmd.exe /c</c> on Windows, <c>/bin/sh -c</c> elsewhere.</summary>
public static class SetupShell {
	/// <summary>The run of <paramref name="command"/> through the shell, in <paramref name="workingDirectory"/>.</summary>
	public static ProcessCaptureRequest Request(string command, string workingDirectory) {
		bool windows = OperatingSystem.IsWindows();
		return new() {
			FileName = windows ? "cmd.exe" : "/bin/sh",
			Arguments = [windows ? "/c" : "-c", command],
			WorkingDirectory = workingDirectory,
		};
	}
}
