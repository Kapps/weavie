using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Weavie.FakeAcp;

// Async tasks in the AIR wire shapes of Claude's and Codex's adapters.
internal sealed partial class FakeAcpAgent {
	private readonly ConcurrentDictionary<string, string> _tasks = new(StringComparer.Ordinal);

	private JsonObject TaskPrompt(string text, CancellationToken ct) {
		switch (text) {
			case "task-held":
			case "task-long":
				string tool = "exec-" + Guid.NewGuid().ToString("N");
				string command = text == "task-long" ? "sleep 30 && " + new string('x', 200) : "sleep 30";
				BackgroundedTool(tool, command);
				SpawnTask(_sessionId!, tool, command, "shell", tool);
				_ = ReleaseTaskAsync(_sessionId!, tool, "release-task", tool, ReportsBack, ct);
				break;
			case "workflow-held":
				string workflow = "wf-" + Guid.NewGuid().ToString("N")[..8];
				SpawnTask(_sessionId!, workflow, "code-review", "workflow", null);
				UpdateOn(_sessionId!, new JsonObject {
					["sessionUpdate"] = "async_task_progress",
					["asyncTaskId"] = workflow,
					["description"] = "Review: correctness",
					["usage"] = new JsonObject { ["totalTokens"] = 1200, ["toolUses"] = 3, ["durationMs"] = 900 },
				});
				_ = ReleaseTaskAsync(_sessionId!, workflow, "release-workflow", null, ReportsBack, ct);
				break;
			// A backgrounded MCP call that fails, reporting its error and output file only at the end, as Claude does.
			case "task-failed":
				string call = "mcp-" + Guid.NewGuid().ToString("N")[..8];
				string output = StatePath(call + ".output");
				File.WriteAllText(output, "consult output" + Environment.NewLine);
				BackgroundedTool(call, "weavie/consultAgent");
				SpawnTask(_sessionId!, call, "Consult Astra", "monitor", null);
				Update(new JsonObject { ["sessionUpdate"] = "tool_call_update", ["toolCallId"] = call, ["status"] = "failed", ["content"] = new JsonArray(new JsonObject { ["type"] = "content", ["content"] = Text("consult tool error") }) });
				UpdateOn(_sessionId!, new JsonObject {
					["sessionUpdate"] = "async_task_state_update",
					["asyncTaskId"] = call,
					["state"] = "failed",
					["summary"] = "No agent named Astra",
					["toolCallId"] = call,
					["outputFilePath"] = output,
				});
				break;
			// Claude's adapter reports a turn it started without a prompt as a task of type "turn".
			case "task-turn":
				string turn = "autonomous-turn-" + Guid.NewGuid().ToString("N")[..8];
				SpawnTask(_sessionId!, turn, "Claude is working", "turn", null);
				_ = ReleaseTaskAsync(_sessionId!, turn, "release-turn", null, false, ct);
				break;
			// Claude announces nothing between scheduling a wake-up and the turn it starts when the wake-up fires.
			case "task-wakeup":
			case "task-wakeup-stop":
				ScheduleWakeupTool(text == "task-wakeup" ? new JsonObject { ["delaySeconds"] = 60, ["reason"] = "check CI" } : new JsonObject { ["stop"] = true });
				if (text == "task-wakeup") _ = FireWakeupAsync(_sessionId!, ct);
				break;
			case "task-in-subagent":
				string child = NextSubagent();
				SpawnSubagent(_sessionId!, child, "Runner", "Run in background");
				SpawnTask(child, "child-task", "child sleep", "shell", null);
				break;
			default:
				throw AcpAdapterException.InvalidParams($"Unknown fake task mode '{text}'.");
		}
		Message("task turn done");
		return new JsonObject { ["stopReason"] = "end_turn" };
	}

	private void BackgroundedTool(string id, string title) {
		Update(Tool(id, title, "in_progress"));
		Update(new JsonObject {
			["sessionUpdate"] = "tool_call_update",
			["toolCallId"] = id,
			["_meta"] = new JsonObject { ["jetbrains"] = new JsonObject { ["air"] = new JsonObject { ["asyncTasks"] = new JsonObject { ["backgrounded"] = true } } } },
		});
	}

	private void SpawnTask(string sessionId, string id, string name, string type, string? toolCallId) {
		_tasks[id] = sessionId;
		var update = new JsonObject {
			["sessionUpdate"] = "async_task_spawned",
			["asyncTaskId"] = id,
			["name"] = name,
			["taskType"] = type,
			["description"] = name + " description",
			["showInTranscript"] = false,
			["canStop"] = true,
		};
		if (toolCallId is not null) update["toolCallId"] = toolCallId;
		UpdateOn(sessionId, update);
	}

	private async Task ReleaseTaskAsync(string sessionId, string id, string release, string? tool, bool reportsBack, CancellationToken ct) {
		await WaitForFileAsync(release, ct).ConfigureAwait(false);
		if (!_tasks.TryRemove(id, out _)) return;
		TaskState(sessionId, id, "completed");
		if (tool is not null) UpdateOn(sessionId, new JsonObject { ["sessionUpdate"] = "tool_call_update", ["toolCallId"] = tool, ["status"] = "completed" });
		else TaskState(sessionId, id, "completed");
		if (reportsBack) await AnswerNotificationAsync(sessionId, ct).ConfigureAwait(false);
	}

	private bool ReportsBack => _fakeMode != "no-background-subagents";

	// Claude answers work that finished after its prompt in a turn it starts itself, once the test lets that turn start.
	private async Task AnswerNotificationAsync(string sessionId, CancellationToken ct) {
		await WaitForFileAsync("start-notification-turn", ct).ConfigureAwait(false);
		AutonomousTurn(sessionId, _ => UpdateOn(sessionId, MessageUpdate("notification answered")));
	}

	// Claude's adapter reports a turn it started without a prompt as a task of type "turn".
	private void AutonomousTurn(string sessionId, Action<string> work) {
		string turn = "autonomous-turn-" + Guid.NewGuid().ToString("N")[..8];
		SpawnTask(sessionId, turn, "Claude is working", "turn", null);
		work(turn);
		_tasks.TryRemove(turn, out _);
		TaskState(sessionId, turn, "completed");
	}

	private async Task FireWakeupAsync(string sessionId, CancellationToken ct) {
		await WaitForFileAsync("fire-wakeup", ct).ConfigureAwait(false);
		AutonomousTurn(sessionId, turn => {
			UpdateOn(sessionId, new JsonObject {
				["sessionUpdate"] = "async_task_progress",
				["asyncTaskId"] = turn,
				["description"] = "A scheduled wakeup fired (set for 2026-11-29T07:32:00.000Z).",
			});
			// The fired turn schedules the next wake-up, then reports progress and a late tool update again.
			if (File.Exists(Path.Combine(Environment.CurrentDirectory, "rearm-wakeup"))) {
				string next = ScheduleWakeupTool(new JsonObject { ["delaySeconds"] = 60, ["reason"] = "check CI again" });
				UpdateOn(sessionId, new JsonObject {
					["sessionUpdate"] = "async_task_progress",
					["asyncTaskId"] = turn,
					["description"] = "A scheduled wakeup fired (set for 2026-11-29T07:32:00.000Z).",
				});
				Update(new JsonObject { ["sessionUpdate"] = "tool_call_update", ["toolCallId"] = next, ["title"] = "ScheduleWakeup" });
			}
		});
	}

	private string ScheduleWakeupTool(JsonObject input) {
		string id = "toolu-" + Guid.NewGuid().ToString("N")[..8];
		var scheduled = Tool(id, "ScheduleWakeup", "pending");
		scheduled["name"] = "ScheduleWakeup";
		Update(scheduled);
		Update(new JsonObject { ["sessionUpdate"] = "tool_call_update", ["toolCallId"] = id, ["rawInput"] = input });
		Update(new JsonObject { ["sessionUpdate"] = "tool_call_update", ["toolCallId"] = id, ["status"] = "completed" });
		return id;
	}

	// Claude acknowledges a stop with a notice; a test may then have it correct the task to completed.
	private JsonObject StopTask(JsonElement parameters) {
		string session = AcpJson.RequiredString(parameters, "sessionId", "async task stop");
		string id = AcpJson.RequiredString(parameters, "asyncTaskId", "async task stop");
		File.AppendAllText(StatePath("stops.log"), $"{session}:{id}{Environment.NewLine}");
		if (!_tasks.TryRemove(id, out string? owner)) return new JsonObject { ["stopped"] = false };
		TaskState(owner, id, "stopped");
		// Codex reports the killed backgrounded command as a failed tool call.
		if (id.StartsWith("exec-", StringComparison.Ordinal)) UpdateOn(owner, new JsonObject { ["sessionUpdate"] = "tool_call_update", ["toolCallId"] = id, ["status"] = "failed" });
		UpdateOn(session, new JsonObject { ["sessionUpdate"] = "notice", ["severity"] = "info", ["title"] = "Task stopped by user", ["description"] = id + "." });
		if (File.Exists(Path.Combine(Environment.CurrentDirectory, "correct-stop"))) TaskState(owner, id, "completed");
		return new JsonObject { ["stopped"] = true };
	}

	private void TaskState(string sessionId, string id, string state) => UpdateOn(sessionId, new JsonObject {
		["sessionUpdate"] = "async_task_state_update",
		["asyncTaskId"] = id,
		["state"] = state,
	});

	// Codex marks a choice question's note companion; Claude names the multi-select its custom field completes.
	private async Task CustomAnswerAsync(bool multiple, CancellationToken ct) {
		var choices = new JsonArray(
			new JsonObject { ["const"] = "Alpha", ["title"] = "Alpha" },
			new JsonObject { ["const"] = "Beta", ["title"] = "Beta" });
		var properties = multiple
			? new JsonObject {
				["question_0"] = new JsonObject { ["type"] = "array", ["title"] = "Pick", ["items"] = new JsonObject { ["anyOf"] = choices } },
				["question_0_custom"] = new JsonObject { ["type"] = "string", ["title"] = "Other", ["_meta"] = Air("customAnswer", new JsonObject { ["questionId"] = "question_0", ["isCustomAnswer"] = true }) },
			}
			: new JsonObject {
				["choice"] = new JsonObject { ["type"] = "string", ["title"] = "Pick", ["oneOf"] = choices },
				["choice_note"] = new JsonObject { ["type"] = "string", ["title"] = "Additional answer or note", ["_meta"] = Air("customAnswer", true) },
			};
		var schema = new JsonObject { ["type"] = "object", ["properties"] = properties };
		if (!multiple) schema["required"] = new JsonArray("choice");
		var result = await Connection().RequestAsync("elicitation/create", new JsonObject {
			["sessionId"] = _sessionId,
			["mode"] = "form",
			["message"] = "Pick one",
			["requestedSchema"] = schema,
		}, ct).ConfigureAwait(false);
		Message("custom answer: " + JsonSerializer.Serialize(result.GetProperty("content")));
	}
}
