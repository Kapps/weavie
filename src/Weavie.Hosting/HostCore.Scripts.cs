using System.Text.Json;
using Weavie.Core;
using Weavie.Core.Commands;
using Weavie.Core.Workspaces;
using Weavie.Hosting.Messaging;
using Weavie.Scripts;

namespace Weavie.Hosting;

// A session's armed scripts as the user acts on them: Stop, a script's full record, and the unload that would pause them.
public sealed partial class HostCore {
	private static void WireScripts(HostSession session) {
		session.Commands.RegisterHandler(CoreCommands.StopScript, async (argsJson, ct) => {
			try {
				string? id = JsonSerializer.Deserialize(argsJson ?? "{}", WireJson.Default.ScriptIdMessage)?.Id;
				if (string.IsNullOrEmpty(id)) return CommandResult.Failure("Stop Script needs the script's 'id'.");
				return await session.Scripts.StopAsync(id, ct).ConfigureAwait(false)
					// The script's row and tab show it stopped; a toast would cover the tab it was stopped from.
					? CommandResult.Success()
					: CommandResult.Failure($"No live script has id '{id}'.");
			} catch (Exception ex) when (ex is JsonException or ScriptException) {
				return CommandResult.Failure(ex.Message);
			}
		});
		session.Bus.Feature("scripts").HandleConcurrent(
			"detail", MessageActivity.Droppable("Loading a script"), WireJson.Default.ScriptIdMessage, WireJson.Default.ScriptDetail,
			(message, _) => Task.FromResult(ScriptProtocol.Detail(
				session.Scripts.Snapshot().FirstOrDefault(script => script.Id == message.Id)
					?? throw new InvalidOperationException($"This session has no script '{message.Id}'."),
				session.Scripts)));
		session.Bus.Feature("scripts").HandleConcurrent(
			"source", MessageActivity.Droppable("Loading captured script source"), WireJson.Default.ScriptSourceRequest, WireJson.Default.StoredText,
			(message, ct) => Task.Run(() => new StoredText(session.Scripts.ReadSource(message.Id, message.Version)), ct));
		session.Bus.Feature("scripts").HandleConcurrent(
			"library", MessageActivity.Droppable("Reading the script library"), WireJson.Default.EmptyPayload, WireJson.Default.ScriptLibraryListMessage,
			(_, ct) => Task.Run(() => ScriptProtocol.Library(session.Scripts.Library), ct));
	}

	// Unloading pauses a session's live scripts until it is loaded again, so it refuses until the caller says to pause them.
	// Passing closes the scripts to new arms, so none armed after the check is paused unasked.
	private static CommandResult? ArmedScriptsRefusal(HostSession? session, bool pauseScripts) {
		if (session is null) return null;
		return session.Scripts.TryCloseForUnload(pauseScripts, out var live)
			? null
			: CommandResult.Failure(
				$"This session has armed scripts: {string.Join(", ", live.Select(script => $"'{script.Name}'"))}. "
					+ "Unloading pauses them until the session is loaded again.",
				JsonSerializer.Serialize(
					new ScriptRefusalData(session.Address, [.. live.Select(ScriptProtocol.Summary)]),
					WireJson.Default.ScriptRefusalData));
	}

	// A deleted session's saved run, scripts and script copies must not resurface in a later session on the same branch (and path).
	private static void ForgetSessionRuns(string worktreePath) {
		var workspace = WorkspaceId.ForPath(worktreePath);
		foreach (string saved in new[] { WeaviePaths.WorkspaceWorkflowRunFile(workspace), WeaviePaths.WorkspaceArmedScriptsFile(workspace) }) {
			try {
				File.Delete(saved);
			} catch (DirectoryNotFoundException) {
				// This session never saved one.
			}
		}
		foreach (string folder in new[] { WeaviePaths.WorkspaceScriptCopiesDir(workspace), WeaviePaths.WorkspaceScriptSourcesDir(workspace) }) {
			if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
		}
	}
}
