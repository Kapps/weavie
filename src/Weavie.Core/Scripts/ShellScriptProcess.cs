using Weavie.Core.Processes;
using Weavie.Scripts;

namespace Weavie.Core.Scripts;

/// <summary>
/// Runs a script through the setup shell with stdin closed, the host's environment, the run's credential variables, and only the
/// <c>weavie</c> CLI's folder prepended to <c>PATH</c>, resolved at each run so an update leaves no stale path.
/// </summary>
/// <param name="workspaceDirectory">The session's Weavie folder; Windows runs a script from a <c>.cmd</c> file here.</param>
/// <param name="helperDirectory">The folder holding <c>script-bin</c>, normally <see cref="AppContext.BaseDirectory"/>.</param>
public sealed class ShellScriptProcess(string workspaceDirectory, string helperDirectory) : IScriptProcess {
	private const string WorktreeVariable = "WEAVIE_SCRIPT_WORKTREE";

	/// <inheritdoc/>
	public async Task<ScriptExit> RunAsync(ScriptLaunch launch, ScriptOutputTail output, CancellationToken ct) {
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
			Environment = new Dictionary<string, string>(launch.Environment, StringComparer.Ordinal) {
				[WorktreeVariable] = launch.WorkingDirectory,
				["PATH"] = ScriptCliBinary.DirectoryIn(helperDirectory) + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH"),
			},
		};
		var exit = await ProcessCapture.RunAsync(request, new TailSink(output), ct).ConfigureAwait(false);
		return new ScriptExit(exit.ExitCode, exit.StartFailure);
	}

	/// <summary>
	/// The <c>.cmd</c> text that runs <paramref name="script"/>, written as UTF-8. cmd echoes each batch line with its
	/// prompt, so echo is off and the output holds only what the script prints, as under <c>/bin/sh -c</c>. cmd reads a
	/// batch file in the console code page, so it switches to UTF-8 for the script's own text. The worktree comes from
	/// the environment, which is UTF-16, and an expanded value is not parsed again; a Windows path can't hold a quote.
	/// </summary>
	internal static string CmdFile(string script) =>
		$"@echo off\r\nchcp 65001 >nul\r\ncd /d \"%{WorktreeVariable}%\" || exit /b 1\r\n{script}";

	private sealed class TailSink(ScriptOutputTail tail) : IProcessOutputSink {
		public void Write(ProcessOutputStream stream, ReadOnlySpan<byte> chunk) => tail.Write(chunk);
	}
}
