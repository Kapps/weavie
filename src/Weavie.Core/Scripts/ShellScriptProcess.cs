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
		string command = launch.Script;
		if (OperatingSystem.IsWindows()) {
			// cmd /c takes one line, so the text runs from a file written fresh from Weavie's copy.
			command = Path.Combine(workspaceDirectory, "scripts", launch.ScriptId + ".cmd");
			Directory.CreateDirectory(Path.GetDirectoryName(command)!);
			File.WriteAllText(command, launch.Script);
		}

		var request = SetupShell.Request(command, launch.WorkingDirectory) with {
			Environment = new Dictionary<string, string>(StringComparer.Ordinal) {
				["WEAVIE_MCP_URL"] = launch.RegistryUrl,
				["WEAVIE_MCP_TOKEN"] = launch.Token,
				["PATH"] = ScriptCliBinary.DirectoryIn(helperDirectory) + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH"),
			},
		};
		return ProcessCapture.RunAsync(request, output, ct);
	}
}
