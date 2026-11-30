using Weavie.Core.Processes;

namespace Weavie.Core.Scripts;

/// <summary>One run's child process: the script text, the folder it runs in, and the registry it calls.</summary>
/// <param name="ScriptId">The script's id.</param>
/// <param name="Script">The shell text.</param>
/// <param name="WorkingDirectory">The session's worktree root.</param>
/// <param name="RegistryUrl">The registry's Streamable HTTP endpoint, given to the child as <c>WEAVIE_MCP_URL</c>.</param>
/// <param name="Token">The run's credential, given to the child as <c>WEAVIE_MCP_TOKEN</c>.</param>
public sealed record ScriptLaunch(string ScriptId, string Script, string WorkingDirectory, string RegistryUrl, string Token);

/// <summary>Runs one script run to its end, handing its output to a sink as it arrives.</summary>
public interface IScriptProcess {
	/// <summary>
	/// Runs <paramref name="launch"/>; when <paramref name="ct"/> fires the child's process tree is killed and an
	/// <see cref="OperationCanceledException"/> is thrown once its output is in <paramref name="output"/>.
	/// </summary>
	Task<ProcessExit> RunAsync(ScriptLaunch launch, IProcessOutputSink output, CancellationToken ct);
}
