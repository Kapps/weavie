using System.Text.Json;
using Weavie.Core.Agents;
using static Weavie.AgentClientProtocol.AcpJson;

namespace Weavie.AgentClientProtocol;

internal sealed partial class AcpBackgroundWork {
	private const string WakeupId = "weavie-wakeup";
	private readonly Dictionary<string, BackgroundTask> _tasks = new(StringComparer.Ordinal);
	// Tasks announced while the root loads history are replays: their later updates are acknowledged, never rendered.
	private readonly HashSet<string> _replayedTasks = new(StringComparer.Ordinal);

	public void ReplayedTask(string asyncTaskId) {
		lock (_gate) _replayedTasks.Add(asyncTaskId);
	}

	public void SpawnTask(AcpConversation sender, JsonElement update) {
		string id = RequiredString(update, "asyncTaskId", "async_task_spawned update");
		string type = RequiredString(update, "taskType", "async_task_spawned update");
		string itemId = "task:" + id;
		// The card lives in the root's transcript, which outlives a subagent that started the task.
		var task = new BackgroundTask(root, root.TurnId(), new AgentBackgroundItem {
			Id = itemId,
			Kind = type == "turn" ? AgentBackgroundKind.Turn : AgentBackgroundKind.Task,
			Name = RequiredString(update, "name", "async_task_spawned update"),
			Type = type,
			Detail = OptionalString(update, "description"),
			LastActivity = null,
			Summary = null,
			OutputPath = null,
			Usage = null,
			State = AgentBackgroundState.Running,
			CanStop = update.TryGetProperty("canStop", out var canStop) && canStop.ValueKind == JsonValueKind.True,
			StartedAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
			EndedAtMs = null,
			TranscriptItemId = null,
		});
		// A background command or monitor is a tool call and spends no model tokens; other tasks run a model.
		task.Account = type is "shell" or "monitor" ? null : sender.DelegatedUsage("Background " + type);
		task.Attribute(update);
		lock (_gate) {
			if (!_tasks.TryAdd(id, task)) throw new AcpProtocolException($"ACP announced async task '{id}' twice.");
			// The turn the agent starts itself is the one that answers finished work.
			if (task.Item.Kind == AgentBackgroundKind.Turn) _turnOwed = false;
		}
		task.PublishCard();
		root.RaiseBackground();
	}

	/// <summary>
	/// Holds the one-shot wake-up Claude scheduled as running work: Claude announces nothing until it fires, and
	/// a restart loses it. A later call replaces it, and one with <c>stop</c> ends it.
	/// </summary>
	public void ScheduleWakeup(JsonElement input) {
		if (input.TryGetProperty("stop", out var stop) && stop.ValueKind == JsonValueKind.True) {
			EndWakeup();
			return;
		}
		var task = new BackgroundTask(root, root.TurnId(), new AgentBackgroundItem {
			Id = "task:" + WakeupId,
			Kind = AgentBackgroundKind.Task,
			Name = "Scheduled wake-up",
			Type = "wake-up",
			Detail = OptionalString(input, "reason"),
			LastActivity = null,
			Summary = null,
			OutputPath = null,
			Usage = null,
			State = AgentBackgroundState.Running,
			CanStop = false,
			StartedAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
			EndedAtMs = null,
			TranscriptItemId = null,
		});
		lock (_gate) _tasks[WakeupId] = task;
		root.RaiseBackground();
	}

	private void EndWakeup() {
		lock (_gate) {
			if (!_tasks.TryGetValue(WakeupId, out var task) || !task.Item.Running) return;
			task.Item = task.Item with { State = AgentBackgroundState.Completed, EndedAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() };
		}
		root.RaiseBackground();
	}

	public void ProgressTask(JsonElement update) {
		bool wakeupFired;
		lock (_gate) {
			if (TaskLocked(update) is not { } task) return;
			// Claude names what started a turn it began on its own. Only the first naming ends the wake-up,
			// since the turn it started may schedule the next one.
			wakeupFired = task.Item.Kind == AgentBackgroundKind.Turn && !task.WakeupFired
				&& OptionalString(update, "description")?.Contains("scheduled wakeup fired", StringComparison.OrdinalIgnoreCase) == true;
			task.WakeupFired |= wakeupFired;
			task.Attribute(update);
			task.Item = task.Item with {
				LastActivity = OptionalString(update, "description") ?? OptionalString(update, "summary")
					?? OptionalString(update, "lastToolName") ?? task.Item.LastActivity,
				Usage = ReadUsage(update) ?? task.Item.Usage,
			};
			task.Account?.Observe(ReadUsage(update)?.TotalTokens, !task.Item.Running);
		}
		if (wakeupFired) EndWakeup();
		root.RaiseBackground();
	}

	public void UpdateTaskState(AcpConversation sender, JsonElement update) {
		var state = RequiredString(update, "state", "async_task_state_update") switch {
			"running" => AgentBackgroundState.Running,
			"paused" => AgentBackgroundState.Paused,
			"completed" => AgentBackgroundState.Completed,
			"failed" => AgentBackgroundState.Failed,
			"stopped" => AgentBackgroundState.Stopped,
			var value => throw new AcpProtocolException($"Unsupported ACP async task state '{value}'."),
		};
		BackgroundTask? task;
		bool changed;
		bool reported = state is AgentBackgroundState.Completed or AgentBackgroundState.Failed && Reported(sender);
		lock (_gate) {
			task = TaskLocked(update);
			if (task is null) return;
			task.Attribute(update);
			var previous = task.Item;
			bool terminal = state is not (AgentBackgroundState.Running or AgentBackgroundState.Paused);
			// A finished task stays finished; only a later terminal state corrects which one.
			changed = (terminal || previous.Running) && previous.State != state;
			if (terminal || previous.Running) {
				task.Item = previous with {
					State = state,
					CanStop = !terminal && previous.CanStop,
					EndedAtMs = terminal ? previous.EndedAtMs ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() : null,
					Summary = OptionalString(update, "summary") ?? previous.Summary,
					Usage = ReadUsage(update) ?? previous.Usage,
				};
			}
			if (reported && previous.Kind != AgentBackgroundKind.Turn && previous.State is not (AgentBackgroundState.Completed or AgentBackgroundState.Failed)) OweTurnLocked();
		}
		task.Account?.Observe(ReadUsage(update)?.TotalTokens, !task.Item.Running);
		if (changed) task.PublishCard();
		root.RaiseBackground();
	}

	/// <summary>Whether the task a backgrounded tool call handed its work to was stopped, so its failure is the stop.</summary>
	public bool Stopped(string toolCallId) {
		lock (_gate) return _tasks.Values.Any(task => task.ToolCallId == toolCallId && task.Item.State == AgentBackgroundState.Stopped);
	}

	/// <summary>The provider id of the task <paramref name="itemId"/> when the user can stop it now.</summary>
	public string? StoppableTask(string itemId) {
		lock (_gate) {
			return _tasks.FirstOrDefault(entry => entry.Value.Item is { Running: true, CanStop: true } item && item.Id == itemId).Key;
		}
	}

	private bool EndTasks(AgentBackgroundState state) {
		BackgroundTask[] ending;
		bool owed;
		long ended = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
		lock (_gate) {
			ending = [.. _tasks.Values.Where(task => task.Item.Running)];
			foreach (var task in ending) task.Item = task.Item with { State = state, CanStop = false, EndedAtMs = ended };
			(owed, _turnOwed) = (_turnOwed, false);
		}
		foreach (var task in ending) {
			task.Account?.Abandon();
			task.PublishCard();
		}
		return ending.Length > 0 || owed;
	}

	private int ClearFinishedTasksLocked() {
		string[] finished = [.. _tasks.Where(entry => !entry.Value.Item.Running).Select(entry => entry.Key)];
		foreach (string id in finished) _tasks.Remove(id);
		return finished.Length;
	}

	// Null for a replayed task; an id never announced is a protocol failure.
	private BackgroundTask? TaskLocked(JsonElement update) {
		string id = RequiredString(update, "asyncTaskId", "async task update");
		return _tasks.TryGetValue(id, out var task) ? task
			: _replayedTasks.Contains(id) ? null
			: throw new AcpProtocolException($"ACP updated unknown async task '{id}'.");
	}

	private static AgentBackgroundUsage? ReadUsage(JsonElement update) =>
		update.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object
			? new(Count(usage, "totalTokens"), Count(usage, "toolUses"), Count(usage, "durationMs"))
			: null;

	private static long? Count(JsonElement usage, string property) =>
		usage.TryGetProperty(property, out _) ? ReadRequiredNonNegativeInt64(usage, property, "async task usage") : null;

	private sealed class BackgroundTask(AcpConversation owner, string turnId, AgentBackgroundItem item) {
		public AgentBackgroundItem Item { get; set; } = item;
		public AcpDelegatedUsage? Account { get; set; }
		public string? ToolCallId { get; private set; }
		public bool WakeupFired { get; set; }

		// Claude may attribute a task's tool call and output file only after announcing it.
		public void Attribute(JsonElement update) {
			ToolCallId = OptionalString(update, "toolCallId") ?? ToolCallId;
			Item = Item with {
				OutputPath = OptionalString(update, "outputFilePath") ?? Item.OutputPath,
				// Claude's workflows report showInTranscript false, so only they get a card; other tasks render as their tool call.
				TranscriptItemId = Workflow ? Item.Id : ToolCallId is null ? null : AcpConversation.ToolItemId(ToolCallId),
			};
		}

		public void PublishCard() {
			if (Workflow) owner.PublishTaskCard(turnId, Item);
		}

		private bool Workflow => Item.Type == "workflow";
	}
}
