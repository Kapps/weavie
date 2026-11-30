using Weavie.Core.Processes;

namespace Weavie.Core.Scripts;

/// <summary>
/// Runs a script through the setup shell with stdin closed, the host's environment, the registry variables, and only the
/// <c>weavie</c> CLI's folder prepended to <c>PATH</c>, resolved at each run so an update leaves no stale path.
/// </summary>
/// <param name="workspaceDirectory">The session's Weavie folder; Windows runs a script from a <c>.cmd</c> file here.</param>
/// <param name="helperDirectory">The folder holding <c>script-bin</c>, normally <see cref="AppContext.BaseDirectory"/>.</param>
public sealed class ShellScriptProcess(string workspaceDirectory, string helperDirectory) : IScriptProcess {
	private const string WorktreeVariable = "WEAVIE_SCRIPT_WORKTREE";

	/// <inheritdoc/>
	public Task<ProcessExit> RunAsync(ScriptLaunch launch, IProcessOutputSink output, CancellationToken ct) {
		ArgumentNullException.ThrowIfNull(launch);
		var shell = SetupShell.Request(launch.Script, launch.WorkingDirectory);
		if (OperatingSystem.IsWindows()) {
			// cmd /c takes one line, so the text runs from a file. cmd parses its command line, so it is given only
			// the file's bare name, from the file's folder, and the file moves to the worktree, read from the environment.
			string folder = Path.Combine(workspaceDirectory, "scripts");
			Directory.CreateDirectory(folder);
			File.WriteAllText(Path.Combine(folder, launch.ScriptId + ".cmd"), CmdFile(launch.Script));
			shell = SetupShell.Request(launch.ScriptId + ".cmd", folder);
		}

		var request = shell with {
			GroupEndsOnExit = true,
			Environment = new Dictionary<string, string>(StringComparer.Ordinal) {
				[WorktreeVariable] = launch.WorkingDirectory,
				["WEAVIE_MCP_URL"] = launch.RegistryUrl,
				["WEAVIE_MCP_TOKEN"] = launch.Token,
				["PATH"] = ScriptCliBinary.DirectoryIn(helperDirectory) + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH"),
			},
		};
		return ProcessCapture.RunAsync(request, output, ct);
	}

	/// <summary>
	/// The <c>.cmd</c> text that runs <paramref name="script"/>, written as UTF-8. cmd reads a batch file in the console
	/// code page, so the first line switches it to UTF-8 for the script's own text. The worktree comes from the
	/// environment, which is UTF-16, and an expanded value is not parsed again; a Windows path can't hold a quote.
	/// </summary>
	internal static string CmdFile(string script) =>
		$"@chcp 65001 >nul\r\n@cd /d \"%{WorktreeVariable}%\" || exit /b 1\r\n{script}";
}
