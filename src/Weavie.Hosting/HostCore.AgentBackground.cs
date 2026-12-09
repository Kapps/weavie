using System.Text.Json;
using Weavie.Core.Agents;
using Weavie.Core.Commands;
using Weavie.Hosting.Messaging;

namespace Weavie.Hosting;

public sealed partial class HostCore {
	private void RegisterAgentBackgroundHandlers(HostSession session) =>
		session.Commands.RegisterHandler(CoreCommands.StopBackgroundTask, async (argsJson, _) => {
			try {
				if (session.Agent.Background is not { } background) return CommandResult.Failure("This agent runs no background tasks.");
				string? id = JsonSerializer.Deserialize(argsJson ?? "{}", WireJson.Default.StopBackgroundTaskCommand)?.Id
					?? background.BackgroundWork.Where(item => item is { Running: true, CanStop: true })
						.MaxBy(item => item.StartedAtMs)?.Id
					?? throw new InvalidOperationException("No background task can be stopped.");
				return await background.StopBackgroundTaskAsync(id).ConfigureAwait(false)
					? CommandResult.Success("Stopped the background task.")
					: CommandResult.Failure("The agent did not stop that background task.");
			} catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException or IOException) {
				return CommandResult.Failure(ex.Message);
			}
		});

	// Actions that stop a session's subagents and background tasks refuse until the caller says to stop them; the
	// refusal names the session so a client can follow its work live.
	private static CommandResult? BackgroundWorkRefusal(HostSession? session, bool stopBackgroundWork) {
		if (stopBackgroundWork || session?.Agent.Background is not { } background) return null;
		AgentBackgroundItem[] running = [.. background.BackgroundWork.Where(item => item.Orphanable)];
		return running.Length == 0
			? null
			: CommandResult.Failure(
				$"This session still has background work running: {string.Join(", ", running.Select(item => $"{item.Name} ({item.Type})"))}. "
					+ "Stopping it ends that work, and its results won't come back.",
				JsonSerializer.Serialize(
					new BackgroundWorkRefusalData(session.Address, [.. running.Select(item => new BackgroundWorkSummary(
						item.Name, item.Type, item.State.ToString().ToLowerInvariant(), item.StartedAtMs))]),
					WireJson.Default.BackgroundWorkRefusalData));
	}

	private static bool StopsBackgroundWork(string? argsJson) => ArgFlag(argsJson, "stopBackgroundWork");

	private static bool ArgFlag(string? argsJson, string name) {
		using var args = JsonDocument.Parse(argsJson ?? "{}");
		return SessionCommands.Flag(args.RootElement, name);
	}

	internal sealed record StopBackgroundTaskCommand(string? Id);

	internal sealed record BackgroundWorkRefusalData(SessionAddress Session, IReadOnlyList<BackgroundWorkSummary> BackgroundWork);

	internal sealed record BackgroundWorkSummary(string Name, string Type, string State, long StartedAtMs);
}
