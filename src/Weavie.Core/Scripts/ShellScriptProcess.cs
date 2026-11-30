using Weavie.Core.Processes;

namespace Weavie.Core.Scripts;

/// <summary>
/// Runs a script through the setup shell with stdin closed, the host's environment, the registry variables, and only the
/// <c>weavie</c> CLI's folder prepended to <c>PATH</c>, resolved at each run so an update leaves no stale path.
/// </summary>
/// <param name="workspaceDirectory">The session's Weavie folder; Windows runs a script from a <c>.cmd</c> file here.</param>
/// <param name="helperDirectory">The folder holding <c>script-bin</c>, normally <see cref="AppContext.BaseDirectory"/>.</param>
public sealed class ShellScriptProcess(string workspaceDirectory, string helperDirectory) : IScriptProcess {
	/// <inheritdoc/>
	public Task<ProcessExit> RunAsync(ScriptLaunch launch, IProcessOutputSink output, CancellationToken ct) {
		ArgumentNullException.ThrowIfNull(launch);
		var shell = SetupShell.Request(launch.Script, launch.WorkingDirectory);
		if (OperatingSystem.IsWindows()) {
			// cmd /c takes one line, so the text runs from a file. cmd parses its command line, so it is given only
			// the file's bare name, from the file's folder, and the file moves to the worktree itself.
			string folder = Path.Combine(workspaceDirectory, "scripts");
			Directory.CreateDirectory(folder);
			File.WriteAllText(Path.Combine(folder, launch.ScriptId + ".cmd"), CmdFile(launch.Script, launch.WorkingDirectory));
			shell = SetupShell.Request(launch.ScriptId + ".cmd", folder);
		}

		var request = shell with {
			Environment = new Dictionary<string, string>(StringComparer.Ordinal) {
				["WEAVIE_MCP_URL"] = launch.RegistryUrl,
				["WEAVIE_MCP_TOKEN"] = launch.Token,
				["PATH"] = ScriptCliBinary.DirectoryIn(helperDirectory) + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH"),
			},
		};
		return ProcessCapture.RunAsync(request, output, ct);
	}

	/// <summary>
	/// The <c>.cmd</c> text that runs <paramref name="script"/> in <paramref name="workingDirectory"/>. A Windows path
	/// can't hold a quote, so quoting covers <c>&amp;</c>, <c>^</c> and the like; a batch file expands <c>%</c> even in
	/// quotes, so it is doubled.
	/// </summary>
	internal static string CmdFile(string script, string workingDirectory) =>
		$"@cd /d \"{workingDirectory.Replace("%", "%%", StringComparison.Ordinal)}\" || exit /b 1\r\n{script}";
}
