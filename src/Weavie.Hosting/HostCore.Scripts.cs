using System.Text.Json;
using Weavie.Core;
using Weavie.Core.Commands;
using Weavie.Core.Workspaces;
using Weavie.Hosting.Messaging;

namespace Weavie.Hosting;

// A session's armed scripts as the user acts on them: Stop, a script's full record, and the unload that would pause them.
public sealed partial class HostCore {
	private static void WireScripts(HostSession session) {
		session.Commands.RegisterHandler(CoreCommands.StopScript, async (argsJson, _) => {
			try {
				string? id = JsonSerializer.Deserialize(argsJson ?? "{}", WireJson.Default.ScriptIdMessage)?.Id;
				if (string.IsNullOrEmpty(id)) return CommandResult.Failure("Stop Script needs the script's 'id'.");
				return await session.Scripts.StopAsync(id).ConfigureAwait(false)
					? CommandResult.Success("Stopped the script.")
					: CommandResult.Failure($"No running script has id '{id}'.");
			} catch (JsonException ex) {
				return CommandResult.Failure(ex.Message);
			}
		});
		session.Bus.Feature("scripts").HandleConcurrent(
			"detail", MessageActivity.Droppable("Loading a script"), WireJson.Default.ScriptIdMessage, WireJson.Default.ScriptDetail,
			(message, _) => Task.FromResult(ScriptProtocol.Detail(
				session.Scripts.Snapshot().FirstOrDefault(script => script.Id == message.Id)
					?? throw new InvalidOperationException($"This session has no script '{message.Id}'."),
				session.Scripts.KeptRuns)));
	}

	// Unloading pauses a session's live scripts until it is loaded again, so it refuses until the caller says to pause them.
	private static CommandResult? ArmedScriptsRefusal(HostSession? session, bool pauseScripts) {
		if (pauseScripts || session is null) return null;
		var live = session.Scripts.Snapshot().Where(script => script.Live).ToList();
		return live.Count == 0
			? null
			: CommandResult.Failure(
				$"This session has armed scripts: {string.Join(", ", live.Select(script => $"'{script.Name}'"))}. "
					+ "Unloading pauses them until the session is loaded again.",
				JsonSerializer.Serialize(
					new ScriptRefusalData(session.Address, [.. live.Select(ScriptProtocol.Summary)]),
					WireJson.Default.ScriptRefusalData));
	}

	// A deleted session's saved run and scripts must not resurface in a later session on the same branch (and path).
	private static void ForgetSessionRuns(string worktreePath) {
		var workspace = WorkspaceId.ForPath(worktreePath);
		foreach (string saved in new[] { WeaviePaths.WorkspaceWorkflowRunFile(workspace), WeaviePaths.WorkspaceArmedScriptsFile(workspace) }) {
			try {
				File.Delete(saved);
			} catch (DirectoryNotFoundException) {
				// This session never saved one.
			}
		}
	}
}
