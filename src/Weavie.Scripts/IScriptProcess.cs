namespace Weavie.Scripts;

/// <summary>One run's child process: the script text, the folder it runs in, and the credential it calls Weavie with.</summary>
/// <param name="ScriptId">The script's id.</param>
/// <param name="Script">The shell text.</param>
/// <param name="WorkingDirectory">The session's worktree root.</param>
/// <param name="Environment">The run's credential variables, given to the child.</param>
public sealed record ScriptLaunch(string ScriptId, string Script, string WorkingDirectory, IReadOnlyDictionary<string, string> Environment);

/// <summary>How one run ended: its exit code, or -1 and why it could not start.</summary>
/// <param name="ExitCode">The exit code.</param>
/// <param name="StartFailure">Why the child could not start, when it couldn't.</param>
public readonly record struct ScriptExit(int ExitCode, Exception? StartFailure);

/// <summary>Runs one script run to its end, handing its merged output to a tail as it arrives.</summary>
public interface IScriptProcess {
	/// <summary>
	/// Runs <paramref name="launch"/> in a process group of its own, which is killed when the shell exits; when
	/// <paramref name="ct"/> fires the group is killed and an <see cref="OperationCanceledException"/> is thrown.
	/// </summary>
	Task<ScriptExit> RunAsync(ScriptLaunch launch, ScriptOutputTail output, CancellationToken ct);
}
