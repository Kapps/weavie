using System.Text.Json;
using System.Text.Json.Nodes;
using Weavie.Core.Agents;
using Weavie.Core.Mcp;

namespace Weavie.FakeAcp;

internal sealed partial class FakeAcpAgent : IAcpAgent {
	private static readonly Lock PromptLogGate = new();
	private readonly TaskCompletionSource _never = new(TaskCreationOptions.RunContinuationsAsynchronously);
	private readonly Lock _gate = new();
	private readonly string? _fakeMode;
	private readonly string _stateDirectory;
	private readonly bool _requiresAuthentication;
	private readonly bool _holdsClose =
		Environment.GetEnvironmentVariable("WEAVIE_FAKE_ACP_MODE") == "held-close";
	private AcpAgentConnection? _connection;
	private TaskCompletionSource<string>? _heldPrompt;
	private string _mode = "default";
	private string _permissionMode = "read-only";
	private string _model = CodexConfigModel() ?? "alpha";
	private string _effort = "low";
	private bool _fast;
	private bool _cancelFails;
	private string _heldMode = "";
	private bool _authenticated;
	private bool _expiredAuthentication;
	private bool _prompted;
	private bool _supportsPlanUpdates;
	private bool _isolated;
	private bool _closed;
	private string? _sessionId;

	public FakeAcpAgent() {
		_fakeMode = Environment.GetCommandLineArgs().Contains("--flatten-replay", StringComparer.Ordinal)
			? "flatten-replay" : Environment.GetEnvironmentVariable("WEAVIE_FAKE_ACP_MODE");
		string root = Environment.GetEnvironmentVariable("WEAVIE_ROOT")
			?? throw new InvalidOperationException("WEAVIE_ROOT is required by the fake ACP agent.");
		_stateDirectory = Path.Combine(root, "fake-acp-state");
		Directory.CreateDirectory(_stateDirectory);
		_requiresAuthentication = _fakeMode is
			"held-authentication" or "agent-authentication" or "side-held-authentication"
			or "terminal-authentication" or "side-terminal-authentication" or "crashing-terminal-authentication";
	}

	private bool TerminalAuthentication =>
		_fakeMode is "terminal-authentication" or "side-terminal-authentication" or "crashing-terminal-authentication";

	public Task TerminalFailure => _never.Task;

	internal void BindFork(string sessionId) => _sessionId = sessionId;

	internal void CopyConnectionState(FakeAcpAgent source) {
		_authenticated = source._authenticated;
		_supportsPlanUpdates = source._supportsPlanUpdates;
		_isolated = source._isolated;
	}

	public void Attach(AcpAgentConnection connection) =>
		_connection = connection ?? throw new ArgumentNullException(nameof(connection));

	public async Task<JsonNode> HandleRequestAsync(
		JsonElement requestId,
		string method,
		JsonElement parameters,
		CancellationToken ct) =>
		method switch {
			"initialize" => Initialize(parameters),
			"authenticate" => await AuthenticateAsync(ct).ConfigureAwait(false),
			"session/new" => _isolated && AcpJson.RequiredArray(parameters, "mcpServers", "session open").GetArrayLength() == 0
				? OpenIsolated()
				: await OpenAsync(parameters, NewSessionId(), replay: false, ct).ConfigureAwait(false),
			"session/load" => await OpenAsync(
				parameters,
				AcpJson.RequiredString(parameters, "sessionId", method),
				replay: true,
				ct).ConfigureAwait(false),
			"session/resume" => await OpenAsync(
				parameters,
				AcpJson.RequiredString(parameters, "sessionId", method),
				replay: false,
				ct).ConfigureAwait(false),
			"session/fork" => await ForkAsync(parameters, ct).ConfigureAwait(false),
			"session/close" => await CloseAsync(parameters, ct).ConfigureAwait(false),
			"session/prompt" => await PromptAsync(parameters, ct).ConfigureAwait(false),
			"session/set_mode" => SetMode(parameters),
			"session/set_config_option" => await SetConfigAsync(parameters, ct).ConfigureAwait(false),
			"_session/steering" => await SteerAsync(parameters, ct).ConfigureAwait(false),
			"_session/async_task/stop" => StopTask(parameters),
			_ => throw new AcpAdapterException(-32601, $"Unknown fake ACP method '{method}'.", null),
		};

	public Task HandleNotificationAsync(string method, JsonElement parameters, CancellationToken ct) {
		if (method == "session/cancel") {
			TaskCompletionSource<string>? held;
			lock (_gate) held = _heldPrompt;
			if (_cancelFails) held?.TrySetException(new AcpAdapterException(-32603, "Synthetic downstream interrupt failure.", null));
			else held?.TrySetResult("cancelled");
		}
		return Task.CompletedTask;
	}

	public ValueTask DisposeAsync() {
		TaskCompletionSource<string>? held;
		lock (_gate) held = _heldPrompt;
		held?.TrySetCanceled();
		return ValueTask.CompletedTask;
	}

	private JsonObject Initialize(JsonElement parameters) {
		if (!parameters.TryGetProperty("protocolVersion", out var version) || version.GetInt32() != 1) {
			throw new AcpAdapterException(-32600, "Fake ACP requires protocol version 1.", null);
		}
		// One file per process: agents probed together at startup share this directory, and Windows refuses a second writer
		// of one file (flake 2026-12-14, https://github.com/Kapps/weavie/actions/runs/49232052791).
		File.WriteAllText(StatePath($"initialize-{Environment.ProcessId}.json"), parameters.GetRawText());
		_supportsPlanUpdates = parameters.TryGetProperty("clientCapabilities", out var capabilities)
			&& capabilities.TryGetProperty("plan", out var plan)
			&& plan.ValueKind == JsonValueKind.Object;
		// Weavie's transient clients offer no filesystem. One that offers no MCP servers either (a probe, a consult, an
		// inference) is isolated; a headless conversation offers Weavie's and opens a session that later processes continue.
		_isolated = capabilities.ValueKind == JsonValueKind.Object && !capabilities.TryGetProperty("fs", out _);
		if (!_supportsPlanUpdates && !_isolated) {
			throw new AcpAdapterException(-32600, "Fake ACP requires plan document support.", null);
		}
		// Claude's adapter advertises background subagents and answers work that ends after its prompt unprompted; Codex's does not.
		var meta = ReportsBack ? Air("capabilities", new JsonArray("backgroundSubagents")) : [];
		meta["steering"] = new JsonObject { ["supported"] = _fakeMode != "no-steering" };
		var response = new JsonObject {
			["protocolVersion"] = 1,
			["agentInfo"] = new JsonObject { ["name"] = "weavie-fake-acp", ["version"] = "1" },
			["authMethods"] = _requiresAuthentication || _fakeMode == "held-fork-authentication"
				? new JsonArray(TerminalAuthentication
					? new JsonObject {
						["id"] = "fake-terminal-login",
						["name"] = "Fake terminal login",
						["type"] = "terminal",
						["args"] = new JsonArray("terminal-login"),
						["env"] = new JsonObject { ["FAKE_LOGIN"] = "1" },
					}
					: new JsonObject {
						["id"] = "fake-login",
						["name"] = "Fake login",
					})
				: [],
			["_meta"] = meta,
		};
		if (_fakeMode != "minimal-capabilities") response["agentCapabilities"] = new JsonObject {
			["loadSession"] = _fakeMode != "resume-only",
			["promptCapabilities"] = new JsonObject {
				["image"] = _fakeMode != "no-images",
				["embeddedContext"] = _fakeMode != "no-embedded-context",
			},
			["sessionCapabilities"] = new JsonObject {
				["resume"] = _fakeMode == "flatten-replay" ? null : new JsonObject(),
				["close"] = _fakeMode == "no-close" ? null : new JsonObject(),
				["fork"] = new JsonObject(),
			},
			["mcpCapabilities"] = new JsonObject { ["http"] = true, ["sse"] = false },
		};
		return response;
	}

	private JsonObject OpenIsolated() {
		_sessionId = "fake-isolated-session";
		var response = Setup();
		response["sessionId"] = _sessionId;
		return response;
	}

	// Exits once the test asks, consuming the request so the restarted agent keeps running.
	private static void CrashOnRequest() => _ = Task.Run(async () => {
		string request = Path.Combine(Environment.CurrentDirectory, "crash-agent");
		while (!File.Exists(request)) await Task.Delay(10, CancellationToken.None).ConfigureAwait(false);
		File.Delete(request);
		Environment.Exit(21);
	});

	private JsonObject Open(JsonElement parameters, string sessionId, bool replay) {
		string ownerPath = StatePath(sessionId + ".owner");
		if (File.Exists(ownerPath)) {
			int owner = int.Parse(File.ReadAllText(ownerPath), System.Globalization.CultureInfo.InvariantCulture);
			if (owner != Environment.ProcessId && IsProcessAlive(owner)) {
				throw new AcpAdapterException(-32603, "Session already has an active writer in another process.", null);
			}
		}
		if (TerminalAuthentication
			&& File.Exists(Path.Combine(Environment.CurrentDirectory, "terminal-authenticated"))) {
			_authenticated = true;
		}
		if (_requiresAuthentication && !_authenticated
			&& (_fakeMode is not ("side-held-authentication" or "side-terminal-authentication") || replay)) {
			if (_fakeMode == "crashing-terminal-authentication") CrashOnRequest();
			throw new AcpAdapterException(-32000, "Sign in to the fake ACP agent.", null);
		}
		if (_fakeMode == "minimal-capabilities") RequireStdioMcp(parameters);
		else _weavieMcp = RequireMcp(parameters);
		_sessionId = sessionId;
		// Which process last opened the session, for a test to watch; session ids repeat across worktrees, so it claims nothing.
		File.WriteAllText(StatePath(sessionId + ".pid"), Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
		if (replay) {
			File.AppendAllText(
				StatePath("loads.log"),
				sessionId + Environment.NewLine);
		}
		if (replay && sessionId == "replay-session") {
			Update(new JsonObject {
				["sessionUpdate"] = "user_message_chunk",
				["messageId"] = "replayed-user-1",
				["content"] = Text("first persisted "),
			});
			Update(new JsonObject {
				["sessionUpdate"] = "user_message_chunk",
				["messageId"] = "replayed-user-1",
				["content"] = Text("prompt"),
			});
			Update(new JsonObject {
				["sessionUpdate"] = "user_message_chunk",
				["messageId"] = "replayed-user-1",
				["content"] = AssistantOnly(Text("hidden guidance chunk")),
			});
			ReplayProgress("first persisted progress");
			PlanDocument("replayed-plan-1", "# First persisted plan");
			Update(new JsonObject {
				["sessionUpdate"] = "agent_message_chunk",
				["messageId"] = "replayed-agent-1",
				["content"] = Text("first persisted response"),
			});
			Update(new JsonObject {
				["sessionUpdate"] = "user_message_chunk",
				["messageId"] = "replayed-guidance",
				["content"] = AssistantOnly(Resource("context://guidance", "hidden guidance")),
			});
			Update(new JsonObject {
				["sessionUpdate"] = "user_message_chunk",
				["messageId"] = "replayed-selection",
				["content"] = AssistantOnly(Resource("file:///workspace/file.cs", "hidden selection")),
			});
			Update(new JsonObject {
				["sessionUpdate"] = "user_message_chunk",
				["messageId"] = "replayed-context-only",
				["content"] = AssistantOnly(Text("hidden selection without markup")),
			});
			Update(new JsonObject {
				["sessionUpdate"] = "user_message_chunk",
				["messageId"] = "replayed-user-2",
				["content"] = Text("second persisted prompt"),
			});
			Update(new JsonObject {
				["sessionUpdate"] = "user_message_chunk",
				["messageId"] = "replayed-user-2",
				["content"] = new JsonObject {
					["type"] = "image",
					["mimeType"] = "image/png",
					["data"] = "cGljdHVyZQ==",
				},
			});
			Update(new JsonObject {
				["sessionUpdate"] = "user_message_chunk",
				["messageId"] = "replayed-user-2",
				["content"] = AssistantOnly(new JsonObject {
					["type"] = "image",
					["mimeType"] = "image/jpeg",
					["data"] = "hidden image",
				}),
			});
			ReplayProgress("second persisted progress");
			PlanDocument("replayed-plan-2", "# Second persisted plan");
			Update(new JsonObject {
				["sessionUpdate"] = "agent_message_chunk",
				["messageId"] = "replayed-agent-2",
				["content"] = Text("persisted transcript"),
			});
			// A finished tool replays as two frames, the first always non-terminal — so a load must judge what
			// is still running only once the replay is over, not frame by frame.
			Update(new JsonObject {
				["sessionUpdate"] = "tool_call",
				["toolCallId"] = "replayed-finished",
				["title"] = "Persisted finished task",
				["kind"] = "execute",
				["status"] = "pending",
			});
			Update(new JsonObject {
				["sessionUpdate"] = "tool_call_update",
				["toolCallId"] = "replayed-finished",
				["status"] = "completed",
			});
			Update(new JsonObject {
				["sessionUpdate"] = "tool_call",
				["toolCallId"] = "replayed-background",
				["title"] = "Persisted background task",
				["kind"] = "execute",
				["status"] = "in_progress",
			});
		}
		if (replay && sessionId != "replay-session") {
			ReplayTranscript(sessionId);
		}
		if (replay) ReplaySubagents(sessionId);
		Update(new JsonObject {
			["sessionUpdate"] = "available_commands_update",
			["availableCommands"] = _fakeMode == "side-no-commands" && sessionId.StartsWith("fake-fork-", StringComparison.Ordinal)
				? [] : new JsonArray(
				new JsonObject {
					["name"] = "compact",
					["description"] = "Compact the fake transcript.",
					["input"] = null,
				},
				new JsonObject {
					["name"] = "review",
					["description"] = "Review with a focus.",
					["input"] = new JsonObject { ["hint"] = "<focus>" },
				},
				new JsonObject {
					["name"] = "hold-command",
					["description"] = "Hold an isolated command turn.",
					["input"] = null,
				},
				new JsonObject {
					["name"] = "clear",
					["description"] = "A provider command the client must shadow.",
					["input"] = null,
				}),
		});
		var response = Setup();
		response["sessionId"] = sessionId;
		return response;
	}

	private static bool IsProcessAlive(int id) {
		try {
			using var process = System.Diagnostics.Process.GetProcessById(id);
			return !process.HasExited;
		} catch (ArgumentException) {
			return false;
		}
	}

	private static string NewSessionId() {
		string path = Path.Combine(Environment.CurrentDirectory, "fake-session-sequence");
		int sequence = File.Exists(path)
			? int.Parse(File.ReadAllText(path), System.Globalization.CultureInfo.InvariantCulture) + 1
			: 1;
		File.WriteAllText(path, sequence.ToString(System.Globalization.CultureInfo.InvariantCulture));
		return sequence == 1 ? "fake-session" : $"fake-session-{sequence}";
	}

	private async Task<JsonObject> ForkAsync(JsonElement parameters, CancellationToken ct) {
		string source = AcpJson.RequiredString(parameters, "sessionId", "session/fork");
		if (!string.Equals(source, _sessionId, StringComparison.Ordinal)) {
			throw AcpAdapterException.InvalidParams("session/fork must target the active fake session.");
		}
		RequireMcp(parameters);
		if (source.StartsWith("fake-fork-", StringComparison.Ordinal) && File.Exists(Path.Combine(Environment.CurrentDirectory, "refuse-nested-fork"))) {
			throw new AcpAdapterException(-32603, "This agent refuses to fork a fork.", null);
		}
		if (!_prompted && !File.Exists(TranscriptPath(source))) {
			throw new AcpAdapterException(-32603, "No transcript exists for this session.", null);
		}
		string sessionId = "fake-fork-" + NewSessionId();
		File.WriteAllText(StatePath(sessionId + ".owner"), Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
		string sourceTranscript = TranscriptPath(source);
		if (File.Exists(sourceTranscript)) File.WriteAllLines(TranscriptPath(sessionId), ForkedTranscript(parameters, sourceTranscript));
		File.AppendAllText(
			StatePath("forks.log"),
			$"{source}->{sessionId}{Environment.NewLine}");
		string started = Path.Combine(Environment.CurrentDirectory, "fork-started");
		if (_fakeMode is "held-fork" or "held-fork-authentication" && !File.Exists(started)) {
			File.WriteAllText(started, sessionId);
			while (!File.Exists(Path.Combine(Environment.CurrentDirectory, "release-fork"))) {
				await Task.Delay(TimeSpan.FromMilliseconds(10), ct).ConfigureAwait(false);
			}
			if (_fakeMode == "held-fork-authentication") {
				throw new AcpAdapterException(-32000, "Sign in to open the fork.", null);
			}
			Connection().Notify("session/update", new JsonObject {
				["sessionId"] = sessionId,
				["update"] = new JsonObject {
					["sessionUpdate"] = "agent_message_chunk",
					["content"] = Text("early fork update"),
				},
			});
		}
		return new JsonObject { ["sessionId"] = sessionId };
	}

	// Honours ACP's AIR fork point: the branch keeps the turns through the named `fork-agent-N` reply.
	private string[] ForkedTranscript(JsonElement parameters, string sourceTranscript) {
		string[] turns = File.ReadAllLines(sourceTranscript);
		if (_fakeMode == "fork-ignores-message" || !parameters.TryGetProperty("_meta", out var meta)) return turns;
		string? messageId = AcpJson.OptionalString(meta.GetProperty("jetbrains").GetProperty("air").GetProperty("fork"), "messageId");
		return messageId?.StartsWith("fork-agent-", StringComparison.Ordinal) == true
			&& int.TryParse(messageId["fork-agent-".Length..], System.Globalization.CultureInfo.InvariantCulture, out int kept)
			&& kept <= turns.Length
			? turns[..kept]
			: throw AcpAdapterException.InvalidParams($"Fork point message {messageId} was not found.");
	}

	private async Task<JsonNode> AuthenticateAsync(CancellationToken ct) {
		if (!_requiresAuthentication) return new JsonObject();
		if (_fakeMode == "agent-authentication") {
			_authenticated = true;
			return new JsonObject();
		}
		File.WriteAllText(Path.Combine(Environment.CurrentDirectory, "authentication-started"), string.Empty);
		try {
			await Task.Delay(Timeout.InfiniteTimeSpan, ct).ConfigureAwait(false);
		} catch (OperationCanceledException) when (ct.IsCancellationRequested) {
			_authenticated = true;
			File.WriteAllText(Path.Combine(Environment.CurrentDirectory, "authentication-completed"), string.Empty);
		}
		return new JsonObject();
	}

	private async Task<JsonObject> CloseAsync(JsonElement parameters, CancellationToken ct) {
		RequireSession(parameters);
		if (_holdsClose) {
			File.WriteAllText(Path.Combine(Environment.CurrentDirectory, "close-started"), string.Empty);
			await Task.Delay(Timeout.InfiniteTimeSpan, ct).ConfigureAwait(false);
		}
		_closed = true;
		TaskCompletionSource<string>? held;
		lock (_gate) held = _heldPrompt;
		held?.TrySetResult("cancelled");
		File.AppendAllText(StatePath("closes.log"), _sessionId + Environment.NewLine);
		// A test opts into an update racing the close by creating late-after-close.
		if (File.Exists(Path.Combine(Environment.CurrentDirectory, "late-after-close"))) Message("late after close");
		SpawnAfterClose();
		return [];
	}

	private async Task<JsonNode> PromptAsync(JsonElement parameters, CancellationToken ct) {
		RequireSession(parameters);
		RecordWirePrompt("session/prompt", parameters);
		_prompted = true;
		var prompt = AcpJson.RequiredArray(parameters, "prompt", "session/prompt");
		string text = PromptText(prompt);
		File.AppendAllText(
			StatePath("prompts.log"),
			$"{_sessionId}:{text}{Environment.NewLine}");
		// A test stages the next turn's instruction in a file, so a scripted turn can answer any prompt.
		string staged = Path.Combine(Environment.CurrentDirectory, "next-instruction");
		if (File.Exists(staged)) {
			text = File.ReadAllText(staged);
			File.Delete(staged);
		}
		var rule = TakePromptRule(text);
		if (rule?["update"] is JsonObject update) Update(update.DeepClone().AsObject());
		var result = await AnswerPromptAsync(prompt, rule?["with"]?.GetValue<string>() ?? text, ct).ConfigureAwait(false);
		if (rule?["usage"] is { } usage) result["usage"] = usage.DeepClone();
		return result;
	}

	private async Task<JsonNode> AnswerPromptAsync(JsonElement prompt, string text, CancellationToken ct) {
		// "hold-then:<prompt>" waits for the test's release-hold, then answers <prompt>, so a test can act while it waits.
		if (text.StartsWith("hold-then:", StringComparison.Ordinal)) {
			await WaitForFileAsync("release-hold", ct).ConfigureAwait(false);
			text = text["hold-then:".Length..];
		}
		foreach (string? context in AssistantContext(prompt)) {
			File.AppendAllText(StatePath("assistant-context.log"), $"{_sessionId}:{context}{Environment.NewLine}");
		}
		var mcpPrompt = McpPromptCatalog.All.FirstOrDefault(candidate => text.StartsWith(candidate.Text, StringComparison.Ordinal));
		if (mcpPrompt is not null) {
			Message($"Received Weavie MCP prompt: {mcpPrompt.Name}. Deterministic fixture acknowledgment only; no action or report submitted.");
			return new JsonObject { ["stopReason"] = "end_turn" };
		}
		if (text == "/compact") {
			RequireIsolatedCommand(prompt, text);
			File.WriteAllText(Path.Combine(Environment.CurrentDirectory, "compact-executed"), string.Empty);
			Message("Compacting completed.");
			return new JsonObject { ["stopReason"] = "end_turn" };
		}
		if (text.StartsWith("/review", StringComparison.Ordinal)) {
			RequireIsolatedCommand(prompt, text);
			int images = prompt.EnumerateArray().Count(block => AcpJson.OptionalString(block, "type") == "image");
			Message("review command: " + text["/review".Length..].Trim() + (images == 0 ? "" : $" [{images} image(s)]"));
			return new JsonObject { ["stopReason"] = "end_turn" };
		}
		if (text == "/hold-command") {
			RequireIsolatedCommand(prompt, text);
			return await HoldAsync(text, ct).ConfigureAwait(false);
		}
		if (text is "hold" or "hold-cancel-error" or "hold-cancelled-request" or "hold-unreported-cancel"
			or "hold-steering-failed" or "hold-steering-rejected") {
			_cancelFails = text == "hold-cancel-error";
			return await HoldAsync(text, ct).ConfigureAwait(false);
		}
		if (text.StartsWith("steer-visibility", StringComparison.Ordinal)) return await SteerVisibilityAsync(
			text.EndsWith("shared", StringComparison.Ordinal),
			text.EndsWith("message", StringComparison.Ordinal) ? "agent_message_chunk" : "agent_thought_chunk", ct).ConfigureAwait(false);
		if (text == "thought-disclosures") return await ThoughtDisclosuresAsync(ct).ConfigureAwait(false);
		if (text is "activity-progress" or "activity-progress-long") return await ActivityProgressAsync(text == "activity-progress-long", ct).ConfigureAwait(false);
		if (text == "activity-mixed") return await ActivityMixedAsync(ct).ConfigureAwait(false);
		if (text == "replies-claude") return await ClaudeRepliesAsync(ct).ConfigureAwait(false);
		if (text == "replies-codex") return CodexReplies();
		if (text == "replies-blocked-stop") return BlockedStops();
		if (text == "replies-no-reply") return NoReplyStop();
		if (text == "replies-cut-short") return CutShortReply(ct);
		if (text == "replies-silent") return SilentTurn();
		if (text is "input-with-parallel-tool" or "permission-with-parallel-tool") return await InteractionAlongsideToolAsync(text == "input-with-parallel-tool", ct).ConfigureAwait(false);
		if (text == "completed-tool-then-hold") return await CompletedToolThenHoldAsync(ct).ConfigureAwait(false);
		if (text == "restart-update-race") return await RestartUpdateRaceAsync(ct).ConfigureAwait(false);
		if (text.StartsWith("subagent", StringComparison.Ordinal)) return await SubagentAsync(text, ct).ConfigureAwait(false);
		if (text.StartsWith("block", StringComparison.Ordinal)) return await BlockCallAsync(text, ct).ConfigureAwait(false);
		// `say:a|b|c` streams one reply in those chunks.
		if (text.StartsWith("say:", StringComparison.Ordinal)) {
			string messageId = Guid.NewGuid().ToString("N");
			foreach (string chunk in text[4..].Split('|')) {
				Update(new JsonObject { ["sessionUpdate"] = "agent_message_chunk", ["messageId"] = messageId, ["content"] = Text(chunk) });
			}
			return new JsonObject { ["stopReason"] = "end_turn" };
		}
		if (text.StartsWith("task", StringComparison.Ordinal) || text == "workflow-held") return TaskPrompt(text, ct);
		if (text.StartsWith("input-custom-answer", StringComparison.Ordinal)) {
			await CustomAnswerAsync(text == "input-custom-answer-multiple", ct).ConfigureAwait(false);
			return new JsonObject { ["stopReason"] = "end_turn" };
		}
		if (text == "rich") RichUpdates();
		else if (text == "background") StartBackground();
		else if (text == "held-background") {
			StartBackground();
			_ = Task.Run(async () => {
				string release = Path.Combine(Environment.CurrentDirectory, "release-background");
				while (!File.Exists(release)) await Task.Delay(10, ct).ConfigureAwait(false);
				Message("held background finished");
				FinishBackground();
			});
		} else if (text == "finish-background") FinishBackground();
		else if (text == "prompt-failure") PromptFailure();
		else if (text == "shared-message-id") SharedMessageId();
		else if (text == "tool-content") ToolContent();
		else if (text == "relative-location") RelativeLocation();
		else if (text == "empty-diff") EmptyDiff();
		else if (text == "refusal") {
			RichUpdates();
			return new JsonObject { ["stopReason"] = "refusal" };
		} else if (text == "malformed-update") {
			Connection().Notify("session/update", new JsonObject { ["sessionId"] = _sessionId });
		} else if (text == "plan-document") PlanDocument("live-plan", "# Implementation plan");
		else if (text.StartsWith("plan-document:", StringComparison.Ordinal)) PlanDocument("live-plan", text["plan-document:".Length..]);
		else if (text == "full-plan") PlanDocument("live-plan", FullPlanMarkdown);
		else if (text == "full-plan-revision") PlanDocument("live-plan", FullPlanMarkdown + "\n\n## Final revision\n\nPreserve the complete revised document.");
		else if (text == "exit-plan-mode") await ExitPlanModeAsync(ct).ConfigureAwait(false);
		else if (text.StartsWith("permission-lifecycle:", StringComparison.Ordinal)) {
			await PermissionLifecycleAsync(text["permission-lifecycle:".Length..], ct).ConfigureAwait(false);
		} else if (text == "plan-revision") PlanDocument("live-plan", "# Revised implementation plan");
		else if (text == "remove-plan") RemovePlan("live-plan");
		else if (text == "item-plan-document") ItemPlanDocument();
		else if (text == "file-plan-document") FilePlanDocument();
		else if (text == "external-file-plan-document") ExternalFilePlanDocument();
		else if (text == "auth-expired" && !_expiredAuthentication) {
			_expiredAuthentication = true;
			_authenticated = false;
			throw new AcpAdapterException(-32000, "Fake credentials expired.", null);
		} else if (text == "permission") await PermissionAsync(ct).ConfigureAwait(false);
		else if (text == "input") await InputAsync(ct).ConfigureAwait(false);
		else if (text == "finding-interview") await FindingInterviewAsync(ct).ConfigureAwait(false);
		else if (text is "complete-stage-with-question" or "hold-after-question") {
			_ = LayoutQuestionAsync(CancellationToken.None);
			if (text == "hold-after-question") await WaitForFileAsync("release-hold", ct).ConfigureAwait(false);
			CompleteCommand();
			await CallWeavieToolAsync("completeStage", """{"outputs":{},"summary":"Ready for review"}""", ct).ConfigureAwait(false);
		} else if (text == "complete-stage-with-finding") {
			await NarratedCallAsync(_sessionId!, "claude", "pinFinding", """{"id":"cause","title":"The saved warning replays."}""", ct).ConfigureAwait(false);
			await CallWeavieToolAsync("completeStage", """{"outputs":{},"summary":"Proposed it."}""", ct).ConfigureAwait(false);
		} else if (text == "input-question") await QuestionAsync(ct).ConfigureAwait(false);
		else if (text == "input-shared-stream") {
			VisibilityContent("agent_message_chunk", "Checking the options.", "layout");
			await LayoutQuestionAsync(ct).ConfigureAwait(false);
		} else if (text == "input-question-long") await LongQuestionAsync(ct).ConfigureAwait(false);
		else if (text == "input-cancel") await InputActionAsync(ct).ConfigureAwait(false);
		else if (text == "input-cancel-race") await InputCancelRaceAsync().ConfigureAwait(false);
		else if (text == "input-null-options") await NullOptionalsInputAsync(ct).ConfigureAwait(false);
		else if (text == "input-default-schema") await DefaultSchemaInputAsync(ct).ConfigureAwait(false);
		else if (text == "input-titled-array") await TitledArrayInputAsync(ct).ConfigureAwait(false);
		else if (text == "url-input") await UrlInputAsync("https://example.test/login", ct).ConfigureAwait(false);
		else if (text == "unsafe-url") await UrlInputAsync("javascript:alert(1)", ct).ConfigureAwait(false);
		else if (text == "password-input") await PasswordInputAsync(ct).ConfigureAwait(false);
		else if (text is "terminal-output" or "terminal-null-optionals") {
			await TerminalOutputAsync(text == "terminal-null-optionals", ct).ConfigureAwait(false);
		} else if (text == "terminal-cancel") await TerminalCancellationAsync(ct).ConfigureAwait(false);
		else if (text == "terminal-wait") await TerminalWaitAsync(ct).ConfigureAwait(false);
		else if (text == "agent-terminal") AgentOwnedTerminal();
		else if (text == "cancel-before-dispatch") await CancelBeforeDispatchAsync().ConfigureAwait(false);
		else if (text == "terminal-failure") await TerminalFailureAsync(ct).ConfigureAwait(false);
		else if (text == "crash-when-released") CrashWhenReleased();
		else if (text.StartsWith("fs-empty:", StringComparison.Ordinal)) {
			await FileSystemAsync(text[9..], string.Empty, ct).ConfigureAwait(false);
		} else if (text.StartsWith("fs:", StringComparison.Ordinal)) {
			await FileSystemAsync(text[3..], "written through ACP", ct).ConfigureAwait(false);
		} else if (text.StartsWith("persist-probe:", StringComparison.Ordinal)) {
			await Task.Delay(TimeSpan.FromMilliseconds(250), CancellationToken.None).ConfigureAwait(false);
			File.WriteAllText(text["persist-probe:".Length..], "provider mutation");
			Message("persistence failure did not stop the provider");
		} else if (text is "context" or "context-after-reset") ContextResult(prompt, text);
		else if (text == "preferences") Message("preferences:" + TextBlocks(prompt, assistant: false).FirstOrDefault(IsPreferences)?.Trim());
		else if (text == "identify-session") Message($"session: {_sessionId}");
		else if (text == "finish-replayed-task") TaskState(_sessionId!, "replayed-task", "completed");
		else if (text == "notices") {
			foreach (string severity in new[] { "info", "warning", "error" }) {
				Update(new JsonObject { ["sessionUpdate"] = "notice", ["severity"] = severity, ["title"] = severity + " title", ["description"] = severity + " detail" });
			}
		} else if (text == "control-state") Message($"control state: {_model}/{_mode}/{_fast}" + (_fakeMode == "model-effort" ? $"/{_effort}" : ""));
		else if (text == "remove-commands") Update(new JsonObject {
			["sessionUpdate"] = "available_commands_update",
			["availableCommands"] = new JsonArray(),
		});
		else if (text == "echo-user") {
			Update(new JsonObject {
				["sessionUpdate"] = "user_message_chunk",
				["messageId"] = "live-user-echo",
				["content"] = Text(text),
			});
			Message("echo: " + text);
		} else if (text == "image") Message("image=" + prompt.EnumerateArray().Any(
			  block => AcpJson.OptionalString(block, "type") == "image"));
		else if (text.StartsWith(WeavieToolPrefix, StringComparison.Ordinal)) {
			string call = text[WeavieToolPrefix.Length..];
			int colon = call.IndexOf(':', StringComparison.Ordinal);
			await CallWeavieToolAsync(call[..colon], call[(colon + 1)..], ct).ConfigureAwait(false);
		} else if (text.StartsWith(WorkflowAnswerPrefix, StringComparison.Ordinal)) {
			await AnswerWorkflowAsync(prompt, text[WorkflowAnswerPrefix.Length..], ct).ConfigureAwait(false);
		} else if (text == "crash") Environment.Exit(19);
		else {
			File.AppendAllText(TranscriptPath(_sessionId!), JsonSerializer.Serialize(prompt) + Environment.NewLine);
			Update(new JsonObject {
				["sessionUpdate"] = "agent_message_chunk",
				["messageId"] = $"fork-agent-{File.ReadLines(TranscriptPath(_sessionId!)).Count()}",
				["content"] = Text("echo: " + text),
			});
		}
		return new JsonObject { ["stopReason"] = "end_turn" };
	}

	private static void CrashWhenReleased() => _ = Task.Run(async () => {
		string release = Path.Combine(Environment.CurrentDirectory, "release-crash");
		while (!File.Exists(release)) {
			await Task.Delay(TimeSpan.FromMilliseconds(10)).ConfigureAwait(false);
		}
		Environment.Exit(20);
	});

	private void ReplayTranscript(string sessionId) {
		string path = TranscriptPath(sessionId);
		if (!File.Exists(path)) return;
		int turn = 0;
		foreach (string line in File.ReadLines(path)) {
			turn++;
			using var document = JsonDocument.Parse(line);
			var prompt = document.RootElement;
			foreach (var block in prompt.EnumerateArray()) {
				Update(new JsonObject {
					["sessionUpdate"] = "user_message_chunk",
					["messageId"] = $"fork-user-{turn}",
					["content"] = _fakeMode == "flatten-replay" ? FlattenBlock(block) : JsonNode.Parse(block.GetRawText()),
				});
			}
			Update(new JsonObject {
				["sessionUpdate"] = "agent_message_chunk",
				["messageId"] = $"fork-agent-{turn}",
				["content"] = Text("echo: " + PromptText(prompt)),
			});
		}
	}

	private static JsonNode? FlattenBlock(JsonElement block) {
		if (block.GetProperty("type").GetString() == "image") {
			return Text($"[@image](data:{block.GetProperty("mimeType").GetString()};base64,{block.GetProperty("data").GetString()})");
		}
		if (block.GetProperty("type").GetString() == "resource" && block.TryGetProperty("resource", out var resource)
			&& resource.TryGetProperty("text", out var text)) {
			string uri = resource.GetProperty("uri").GetString()!;
			string link = uri.StartsWith("file:", StringComparison.Ordinal) ? $"[@{uri[(uri.LastIndexOf('/') + 1)..]}]({uri})" : uri;
			return Text($"{link}\n<context ref=\"{uri}\">\n{text.GetString()}\n</context>");
		}
		var content = JsonNode.Parse(block.GetRawText())!;
		content.AsObject().Remove("annotations");
		return content;
	}

	private string TranscriptPath(string sessionId) => StatePath($"session-transcript-{sessionId}.log");

	private string StatePath(string name) => Path.Combine(_stateDirectory, name);

	// As claude-agent-acp reads it: the command is the first block, exactly; only assistant-audience context may follow.
	private static void RequireIsolatedCommand(JsonElement prompt, string text) {
		var block = prompt[0];
		if (AcpJson.OptionalString(block, "type") != "text"
			|| AcpJson.OptionalString(block, "text") != text) {
			throw new AcpAdapterException(-32602, $"Command '{text}' was not one exact text block.", null);
		}
		if (prompt.EnumerateArray().Skip(1).Any(next => AcpJson.OptionalString(next, "type") != "image" && !IsAssistantAudience(next))) {
			throw new AcpAdapterException(-32602, $"Command '{text}' included non-command prompt blocks.", null);
		}
	}

	// "hold-unreported-cancel" ends a cancelled turn without a final tool update, as claude-agent-acp does.
	private async Task<JsonNode> HoldAsync(string mode, CancellationToken ct) {
		string toolCallId = $"hold-{Guid.NewGuid():N}";
		var completion = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
		lock (_gate) {
			_heldPrompt = completion;
			_heldMode = mode;
		}
		File.WriteAllText(Path.Combine(Environment.CurrentDirectory, "hold-started"), string.Empty);
		_ = Task.Run(async () => {
			await WaitForFileAsync("release-hold", ct).ConfigureAwait(false);
			completion.TrySetResult("released");
		}, ct);
		Update(new JsonObject {
			["sessionUpdate"] = "tool_call",
			["toolCallId"] = toolCallId,
			["title"] = "Waiting for steering",
			["kind"] = "execute",
			["status"] = "in_progress",
		});
		using var registration = ct.Register(() => completion.TrySetCanceled(ct));
		string result = await completion.Task.ConfigureAwait(false);
		lock (_gate) _heldPrompt = null;
		if (result == "cancelled" && mode == "hold-unreported-cancel") return new JsonObject { ["stopReason"] = "cancelled" };
		Update(new JsonObject {
			["sessionUpdate"] = "tool_call_update",
			["toolCallId"] = toolCallId,
			["status"] = result == "cancelled" ? "failed" : "completed",
		});
		Message("steered: " + result);
		if (result == "cancelled" && mode == "hold-cancelled-request") {
			throw new AcpAdapterException(-32800, "Request cancelled.", null);
		}
		return new JsonObject { ["stopReason"] = result == "cancelled" ? "cancelled" : "end_turn" };
	}

	private async Task<JsonNode> RestartUpdateRaceAsync(CancellationToken ct) {
		Update(new JsonObject {
			["sessionUpdate"] = "tool_call",
			["toolCallId"] = "restart-update-race",
			["title"] = "Waiting to publish a concurrent update",
			["kind"] = "execute",
			["status"] = "in_progress",
		});
		string trigger = Path.Combine(Environment.CurrentDirectory, "release-restart-update");
		_ = Task.Run(async () => {
			while (!File.Exists(trigger)) await Task.Delay(10, ct).ConfigureAwait(false);
			Update(new JsonObject {
				["sessionUpdate"] = "available_commands_update",
				["availableCommands"] = new JsonArray(new JsonObject {
					["name"] = "stale-command",
					["description"] = "Command from the replaced generation.",
					["input"] = null,
				}),
			});
			File.WriteAllText(Path.Combine(Environment.CurrentDirectory, "restart-update-sent"), string.Empty);
		}, ct);
		await Task.Delay(Timeout.InfiniteTimeSpan, ct).ConfigureAwait(false);
		return new JsonObject();
	}

	private async Task<JsonObject> SteerAsync(JsonElement parameters, CancellationToken ct) {
		RequireSession(parameters);
		RecordWirePrompt("_session/steering", parameters);
		string text = PromptText(AcpJson.RequiredArray(parameters, "prompt", "_session/steering"));
		if (text == "held-steering") {
			File.WriteAllText(Path.Combine(Environment.CurrentDirectory, "steering-started"), string.Empty);
			string release = Path.Combine(Environment.CurrentDirectory, "release-steering");
			while (!File.Exists(release)) await Task.Delay(10, ct).ConfigureAwait(false);
			return new JsonObject { ["outcome"] = "promptRequired" };
		}
		if (text.StartsWith("/compact", StringComparison.Ordinal)
			|| text.StartsWith("/review", StringComparison.Ordinal)) {
			File.WriteAllText(Path.Combine(Environment.CurrentDirectory, "command-steered"), text);
		}
		if (text == "complete-url") {
			Connection().Notify("elicitation/complete", new JsonObject {
				["elicitationId"] = "fake-browser-login",
			});
			Message("URL completion notification sent");
			return new JsonObject { ["outcome"] = "injected" };
		}
		TaskCompletionSource<string>? held;
		string heldMode;
		lock (_gate) (held, heldMode) = (_heldPrompt, _heldMode);
		if (held is null || held.Task.IsCompleted) return new JsonObject { ["outcome"] = "promptRequired" };
		// As codex-acp answers a steer into a turn Codex cannot steer, such as /compact.
		if (heldMode == "hold-steering-failed") return new JsonObject { ["outcome"] = "failed" };
		if (heldMode == "hold-steering-rejected") throw new AcpAdapterException(-32600, "The running turn cannot be steered.", null);
		held.TrySetResult(text);
		return new JsonObject { ["outcome"] = "injected" };
	}

	private void RichUpdates() {
		Update(new JsonObject {
			["sessionUpdate"] = "agent_thought_chunk",
			["messageId"] = "thought",
			["content"] = Text("inspect"),
		});
		Update(new JsonObject {
			["sessionUpdate"] = "tool_call",
			["toolCallId"] = "edit",
			["title"] = "Edit file",
			["kind"] = "edit",
			["status"] = "in_progress",
			["locations"] = new JsonArray(new JsonObject {
				["path"] = Path.Combine(Environment.CurrentDirectory, "sample.txt"),
				["line"] = 7,
			}),
		});
		Update(new JsonObject {
			["sessionUpdate"] = "plan",
			["entries"] = new JsonArray(
				new JsonObject { ["content"] = "Inspect", ["status"] = "completed", ["priority"] = "medium" },
				new JsonObject { ["content"] = "Implement", ["status"] = "in_progress", ["priority"] = "high" }),
		});
		Update(new JsonObject {
			["sessionUpdate"] = "tool_call_update",
			["toolCallId"] = "edit",
			["status"] = "completed",
			["content"] = new JsonArray(new JsonObject {
				["type"] = "diff",
				["path"] = Path.Combine(Environment.CurrentDirectory, "sample.txt"),
				["oldText"] = "old",
				["newText"] = "new",
			}),
		});
		Update(new JsonObject { ["sessionUpdate"] = "usage_update", ["used"] = 123, ["size"] = 4096 });
		// Usage windows ride the same update through Claude's vendor _meta extension.
		Update(new JsonObject {
			["sessionUpdate"] = "usage_update",
			["used"] = 123,
			["size"] = 4096,
			["_meta"] = new JsonObject {
				["_claude/rateLimit"] = new JsonObject {
					["status"] = "allowed_warning",
					["rateLimitType"] = "seven_day",
					["utilization"] = 0.62,
					["resetsAt"] = 4102444800,
				},
			},
		});
		Message("rich response");
	}

	private void SharedMessageId() {
		foreach (string kind in new[] { "agent_thought_chunk", "agent_message_chunk" }) {
			Update(new JsonObject {
				["sessionUpdate"] = kind,
				["messageId"] = "assistant-only-message",
				["content"] = AssistantOnly(Text("hidden assistant content")),
			});
		}
		foreach (string text in new[] { "deep ", "thought" }) {
			Update(new JsonObject {
				["sessionUpdate"] = "agent_thought_chunk",
				["messageId"] = "shared-api-message",
				["content"] = Text(text),
			});
		}
		foreach (string text in new[] { "final ", "answer" }) {
			Update(new JsonObject {
				["sessionUpdate"] = "agent_message_chunk",
				["messageId"] = "shared-api-message",
				["content"] = Text(text),
			});
		}
	}

	private void ToolContent() {
		Update(new JsonObject {
			["sessionUpdate"] = "tool_call",
			["toolCallId"] = "content",
			["title"] = "Rich tool content",
			["kind"] = "read",
			["status"] = "in_progress",
		});
		Update(new JsonObject {
			["sessionUpdate"] = "tool_call_update",
			["toolCallId"] = "content",
			["status"] = "completed",
			["content"] = new JsonArray(
				Content(AssistantOnly(Text("hidden tool text"))),
				Content(Text("tool text")),
				Content(new JsonObject {
					["type"] = "image",
					["mimeType"] = "image/png",
					["data"] = "aW1hZ2U=",
				}),
				Content(new JsonObject {
					["type"] = "resource_link",
					["uri"] = "https://example.test/result",
					["name"] = "Result",
				}),
				Content(new JsonObject {
					["type"] = "resource",
					["resource"] = new JsonObject {
						["uri"] = "file:///result.txt",
						["mimeType"] = "text/plain",
						["text"] = "embedded text",
					},
				})),
		});
	}

	private void EmptyDiff() {
		Update(new JsonObject {
			["sessionUpdate"] = "tool_call",
			["toolCallId"] = "empty-diff",
			["title"] = "Empty file",
			["kind"] = "edit",
			["status"] = "in_progress",
		});
		Update(new JsonObject {
			["sessionUpdate"] = "tool_call_update",
			["toolCallId"] = "empty-diff",
			["status"] = "completed",
			["content"] = new JsonArray(new JsonObject {
				["type"] = "diff",
				["path"] = Path.Combine(Environment.CurrentDirectory, "empty.txt"),
				["oldText"] = "before",
				["newText"] = string.Empty,
			}),
		});
	}

	private static JsonObject Content(JsonObject block) => new() {
		["type"] = "content",
		["content"] = block,
	};

	private void StartBackground() => Update(new JsonObject {
		["sessionUpdate"] = "tool_call",
		["toolCallId"] = "subagent",
		["title"] = "Background agent",
		["kind"] = "execute",
		["status"] = "in_progress",
	});

	private void FinishBackground() {
		Update(new JsonObject {
			["sessionUpdate"] = "tool_call_update",
			["toolCallId"] = "subagent",
			["status"] = "completed",
		});
		Message("background finished");
	}

	private void PromptFailure() {
		Update(new JsonObject {
			["sessionUpdate"] = "tool_call",
			["toolCallId"] = "foreground-failure",
			["title"] = "Foreground command",
			["kind"] = "execute",
			["status"] = "in_progress",
		});
		StartBackground();
		throw new AcpAdapterException(-32009, "Synthetic prompt failure.", null);
	}

	private async Task PermissionAsync(CancellationToken ct) {
		var result = await Connection().RequestAsync("session/request_permission", new JsonObject {
			["sessionId"] = _sessionId,
			["toolCall"] = new JsonObject {
				["toolCallId"] = "permission-tool",
				["title"] = "Run protected action",
				["kind"] = "execute",
				["rawInput"] = new JsonObject { ["command"] = "npm test -- --run", ["cwd"] = Environment.CurrentDirectory },
			},
			["options"] = new JsonArray(
				new JsonObject { ["optionId"] = "allow-once", ["name"] = "Allow", ["kind"] = "allow_once" },
				new JsonObject { ["optionId"] = "allow-always", ["name"] = "Always allow", ["kind"] = "allow_always" },
				new JsonObject { ["optionId"] = "reject", ["name"] = "Reject", ["kind"] = "reject_once" }),
		}, ct).ConfigureAwait(false);
		Message("permission: " + result.GetProperty("outcome").GetProperty("optionId").GetString());
	}

	private async Task InputAsync(CancellationToken ct) {
		var result = await Connection().RequestAsync("elicitation/create", new JsonObject {
			["sessionId"] = _sessionId,
			["mode"] = "form",
			["message"] = "Choose a value",
			["requestedSchema"] = new JsonObject {
				["type"] = "object",
				["properties"] = new JsonObject {
					["choice"] = new JsonObject {
						["type"] = "string",
						["title"] = "Choice",
						["description"] = "Which value?",
						["oneOf"] = new JsonArray(
							new JsonObject {
								["const"] = "one",
								["title"] = "One",
								["description"] = "The first value, described in its own words.",
							},
							new JsonObject {
								["const"] = "two",
								["title"] = "Two",
								["description"] = "The second value, with a description of its own.",
							}),
					},
				},
				["required"] = new JsonArray("choice"),
			},
		}, ct).ConfigureAwait(false);
		Message("input: " + result.GetProperty("content").GetProperty("choice").GetString());
	}

	private async Task InputActionAsync(CancellationToken ct) {
		var result = await Connection().RequestAsync(
			"elicitation/create",
			FormElicitation(new JsonObject {
				["value"] = new JsonObject { ["type"] = "string", ["title"] = "Value" },
			}),
			ct).ConfigureAwait(false);
		Message("input action: " + AcpJson.RequiredString(result, "action", "elicitation response"));
	}

	private async Task NullOptionalsInputAsync(CancellationToken ct) {
		var result = await Connection().RequestAsync(
			"elicitation/create",
			FormElicitation(new JsonObject {
				["text"] = new JsonObject {
					["type"] = "string",
					["title"] = "Text",
					["enum"] = null,
					["oneOf"] = null,
				},
				["values"] = new JsonObject {
					["type"] = "array",
					["title"] = "Values",
					["items"] = new JsonObject {
						["type"] = "string",
						["enum"] = null,
						["anyOf"] = null,
					},
				},
			}),
			ct).ConfigureAwait(false);
		var content = result.GetProperty("content");
		Message($"null options: {content.GetProperty("text").GetString()} | "
			+ string.Join(",", content.GetProperty("values").EnumerateArray().Select(value => value.GetString())));
	}

	private async Task DefaultSchemaInputAsync(CancellationToken ct) {
		var result = await Connection().RequestAsync("elicitation/create", new JsonObject {
			["sessionId"] = _sessionId,
			["mode"] = "form",
			["message"] = "Confirm the empty form",
			["requestedSchema"] = new JsonObject(),
		}, ct).ConfigureAwait(false);
		Message("default schema action: " + AcpJson.RequiredString(result, "action", "elicitation response"));
	}

	private async Task TitledArrayInputAsync(CancellationToken ct) {
		var result = await Connection().RequestAsync("elicitation/create", new JsonObject {
			["sessionId"] = _sessionId,
			["mode"] = "form",
			["message"] = "Choose values",
			["requestedSchema"] = new JsonObject {
				["properties"] = new JsonObject {
					["values"] = new JsonObject {
						["type"] = "array",
						["title"] = "Values",
						["items"] = new JsonObject {
							["anyOf"] = new JsonArray(
								new JsonObject { ["const"] = "one", ["title"] = "One" },
								new JsonObject { ["const"] = "two", ["title"] = "Two" }),
						},
					},
				},
				["required"] = new JsonArray("values"),
			},
		}, ct).ConfigureAwait(false);
		Message("titled array: " + string.Join(",", result.GetProperty("content")
			.GetProperty("values").EnumerateArray().Select(value => value.GetString())));
	}

	private async Task UrlInputAsync(string url, CancellationToken ct) {
		var result = await Connection().RequestAsync("elicitation/create", new JsonObject {
			["sessionId"] = _sessionId,
			["mode"] = "url",
			["elicitationId"] = "fake-browser-login",
			["message"] = "Authenticate in your browser",
			["url"] = url,
		}, ct).ConfigureAwait(false);
		Message("URL action: " + AcpJson.RequiredString(result, "action", "URL elicitation response"));
	}

	private async Task PasswordInputAsync(CancellationToken ct) {
		await Connection().RequestAsync(
			"elicitation/create",
			FormElicitation(new JsonObject {
				["credential"] = new JsonObject {
					["type"] = "string",
					["title"] = "Credential",
					["format"] = "password",
				},
			}),
			ct).ConfigureAwait(false);
	}

	private JsonObject FormElicitation(JsonObject properties) => new() {
		["sessionId"] = _sessionId,
		["mode"] = "form",
		["message"] = "Provide a value",
		["requestedSchema"] = new JsonObject {
			["type"] = "object",
			["properties"] = properties,
		},
	};

	private async Task FileSystemAsync(string path, string content, CancellationToken ct) {
		await Connection().RequestAsync("fs/write_text_file", new JsonObject {
			["sessionId"] = _sessionId,
			["path"] = path,
			["content"] = content,
		}, ct).ConfigureAwait(false);
		var result = await Connection().RequestAsync("fs/read_text_file", new JsonObject {
			["sessionId"] = _sessionId,
			["path"] = path,
			["line"] = 1,
		}, ct).ConfigureAwait(false);
		Message("fs: " + result.GetProperty("content").GetString());
	}

	// Shipping agents run commands themselves and embed a terminal id the client never created.
	private void AgentOwnedTerminal() {
		Update(new JsonObject {
			["sessionUpdate"] = "tool_call",
			["toolCallId"] = "agent-exec",
			["title"] = "echo hello",
			["kind"] = "execute",
			["status"] = "in_progress",
			["content"] = new JsonArray(new JsonObject {
				["type"] = "terminal",
				["terminalId"] = "agent-owned-terminal",
			}),
		});
		Update(new JsonObject {
			["sessionUpdate"] = "tool_call_update",
			["toolCallId"] = "agent-exec",
			["status"] = "completed",
			["rawOutput"] = "hello",
		});
		Message("agent terminal finished");
	}

	private async Task TerminalFailureAsync(CancellationToken ct) {
		await Connection().RequestAsync("terminal/create", new JsonObject {
			["sessionId"] = _sessionId,
			["command"] = Path.Combine(Path.GetTempPath(), "weavie-missing-terminal-command"),
			["args"] = new JsonArray(),
		}, ct).ConfigureAwait(false);
	}

	private async Task TerminalOutputAsync(bool nullOptionals, CancellationToken ct) {
		string executable = Environment.ProcessPath
			?? throw new InvalidOperationException("The fake ACP executable path is unavailable.");
		var request = new JsonObject {
			["sessionId"] = _sessionId,
			["command"] = executable,
			["args"] = new JsonArray("terminal-output"),
		};
		if (nullOptionals) {
			request["cwd"] = null;
			request["outputByteLimit"] = null;
		}
		var created = await Connection().RequestAsync("terminal/create", request, ct).ConfigureAwait(false);
		string terminalId = AcpJson.RequiredString(created, "terminalId", "terminal/create response");
		var exited = await Connection().RequestAsync("terminal/wait_for_exit", new JsonObject {
			["sessionId"] = _sessionId,
			["terminalId"] = terminalId,
		}, ct).ConfigureAwait(false);
		var output = await Connection().RequestAsync("terminal/output", new JsonObject {
			["sessionId"] = _sessionId,
			["terminalId"] = terminalId,
		}, ct).ConfigureAwait(false);
		await Connection().RequestAsync("terminal/release", new JsonObject {
			["sessionId"] = _sessionId,
			["terminalId"] = terminalId,
		}, ct).ConfigureAwait(false);
		string captured = AcpJson.RequiredString(output, "output", "terminal/output response");
		Message(
			$"terminal: stdout={captured.Contains("stdout-tail", StringComparison.Ordinal)}"
			+ $";stderr={captured.Contains("stderr-tail", StringComparison.Ordinal)}"
			+ $";exit={exited.GetProperty("exitCode").GetInt32()}");
	}

	private async Task TerminalCancellationAsync(CancellationToken ct) {
		string executable = Environment.ProcessPath
			?? throw new InvalidOperationException("The fake ACP executable path is unavailable.");
		var created = await Connection().RequestAsync("terminal/create", new JsonObject {
			["sessionId"] = _sessionId,
			["command"] = executable,
			["args"] = new JsonArray("terminal-hold"),
		}, ct).ConfigureAwait(false);
		string terminalId = AcpJson.RequiredString(created, "terminalId", "terminal/create response");
		using var cancellation = new CancellationTokenSource();
		var waiting = Connection().RequestAsync("terminal/wait_for_exit", new JsonObject {
			["sessionId"] = _sessionId,
			["terminalId"] = terminalId,
		}, cancellation.Token);
		await Connection().RequestAsync("terminal/output", new JsonObject {
			["sessionId"] = _sessionId,
			["terminalId"] = terminalId,
		}, ct).ConfigureAwait(false);
		cancellation.Cancel();
		try {
			await waiting.ConfigureAwait(false);
			throw new InvalidOperationException("The cancelled terminal wait completed successfully.");
		} catch (OperationCanceledException) when (cancellation.IsCancellationRequested) {
		}
		await Connection().RequestAsync("terminal/kill", new JsonObject {
			["sessionId"] = _sessionId,
			["terminalId"] = terminalId,
		}, ct).ConfigureAwait(false);
		await Connection().RequestAsync("terminal/release", new JsonObject {
			["sessionId"] = _sessionId,
			["terminalId"] = terminalId,
		}, ct).ConfigureAwait(false);
		Message("terminal wait cancelled; connection alive");
	}

	// Cancels the form only once the client is publishing its card.
	private async Task InputCancelRaceAsync() {
		using var cancellation = new CancellationTokenSource();
		var request = Connection().RequestAsync("elicitation/create", FormElicitation(new JsonObject {
			["value"] = new JsonObject { ["type"] = "string", ["title"] = "Value" },
		}), cancellation.Token);
		string publishing = Path.Combine(Environment.CurrentDirectory, "input-publishing");
		while (!File.Exists(publishing)) await Task.Delay(10, CancellationToken.None).ConfigureAwait(false);
		cancellation.Cancel();
		File.WriteAllText(Path.Combine(Environment.CurrentDirectory, "input-cancel-sent"), string.Empty);
		try {
			await request.ConfigureAwait(false);
		} catch (OperationCanceledException) when (cancellation.IsCancellationRequested) {
		}
		Message("input cancel race settled");
	}

	private async Task CancelBeforeDispatchAsync() {
		using var cancellation = new CancellationTokenSource();
		var request = Connection().RequestAsync("terminal/wait_for_exit", new JsonObject {
			["sessionId"] = _sessionId,
			["terminalId"] = "never-dispatched",
		}, cancellation.Token);
		cancellation.Cancel();
		try {
			await request.ConfigureAwait(false);
			throw new InvalidOperationException("The immediately cancelled request completed successfully.");
		} catch (OperationCanceledException) when (cancellation.IsCancellationRequested) {
		}
		var result = await Connection().RequestAsync("fs/read_text_file", new JsonObject {
			["sessionId"] = _sessionId,
			["path"] = Path.Combine(Directory.GetCurrentDirectory(), "missing.txt"),
		}, CancellationToken.None).ConfigureAwait(false);
		Message("cancel-before-dispatch handled: " + result.GetProperty("content").GetString());
	}

	private void ContextResult(JsonElement prompt, string label) {
		bool guidance = prompt.EnumerateArray().Any(block => ResourceUri(block) == "weavie://instructions");
		bool selection = prompt.EnumerateArray().Any(block => ResourceUri(block)?.EndsWith("#selection", StringComparison.Ordinal) == true);
		Message($"{label}:guidance={guidance};selection={selection}");
	}

	private JsonObject SetMode(JsonElement parameters) {
		RequireSession(parameters);
		if (_fakeMode == "mirrored-mode") {
			throw AcpAdapterException.InvalidParams("The mirrored mode axis is written through set_config_option.");
		}
		_mode = AcpJson.RequiredString(parameters, "modeId", "session/set_mode");
		return Setup();
	}

	// codex-acp starts its sessions on the model its CODEX_CONFIG names.
	private static string? CodexConfigModel() {
		if (Environment.GetEnvironmentVariable("CODEX_CONFIG") is not { } config) return null;
		using var document = JsonDocument.Parse(config);
		return document.RootElement.TryGetProperty("model", out var model) ? model.GetString() : null;
	}

	private async Task<JsonObject> SetConfigAsync(JsonElement parameters, CancellationToken ct) {
		RequireSession(parameters);
		string id = AcpJson.RequiredString(parameters, "configId", "session/set_config_option");
		var value = parameters.GetProperty("value");
		if (id == "model") {
			string model = value.GetString() ?? throw AcpAdapterException.InvalidParams("model must be a string");
			if (model == "beta") {
				File.WriteAllText(Path.Combine(Environment.CurrentDirectory, "control-started"), string.Empty);
				await Task.Delay(TimeSpan.FromMilliseconds(200), ct).ConfigureAwait(false);
			}
			await HoldOnceAsync("control", ct).ConfigureAwait(false);
			_model = model;
		} else if (id == "fast") _fast = value.GetBoolean();
		else if (id == "effort" && _fakeMode == "model-effort" && _model == "beta") {
			_effort = value.GetString() ?? throw AcpAdapterException.InvalidParams("effort must be a string");
		} else if (id == "mode" && _fakeMode == "mirrored-mode") {
			_mode = value.GetString() ?? throw AcpAdapterException.InvalidParams("mode must be a string");
		} else if (_fakeMode == "collaboration-mode" && id == "collaboration_mode") {
			_mode = value.GetString() ?? throw AcpAdapterException.InvalidParams("collaboration_mode must be a string");
		} else if (_fakeMode == "collaboration-mode" && id == "mode") {
			_permissionMode = value.GetString() ?? throw AcpAdapterException.InvalidParams("mode must be a string");
		} else throw AcpAdapterException.InvalidParams($"Unknown fake config '{id}'.");
		return Setup();
	}

	private void ReplayProgress(string text) => Update(new JsonObject {
		["sessionUpdate"] = "plan",
		["entries"] = new JsonArray(new JsonObject {
			["content"] = text,
			["status"] = "completed",
			["priority"] = "medium",
		}),
	});

	private void PlanDocument(string planId, string content) {
		if (!_supportsPlanUpdates) throw new InvalidOperationException("The client did not advertise plan updates.");
		Update(new JsonObject {
			["sessionUpdate"] = "plan_update",
			["plan"] = new JsonObject {
				["type"] = "markdown",
				["planId"] = planId,
				["content"] = content,
			},
		});
	}

	private void ItemPlanDocument() => Update(new JsonObject {
		["sessionUpdate"] = "plan_update",
		["plan"] = new JsonObject {
			["type"] = "items",
			["planId"] = "item-plan",
			["entries"] = new JsonArray(
				new JsonObject { ["content"] = "Inspect", ["status"] = "completed", ["priority"] = "medium" },
				new JsonObject { ["content"] = "Implement", ["status"] = "pending", ["priority"] = "high" }),
		},
	});

	private void FilePlanDocument() {
		string path = Path.Combine(Environment.CurrentDirectory, "file-plan.md");
		File.WriteAllText(path, "# File plan");
		Update(new JsonObject {
			["sessionUpdate"] = "plan_update",
			["plan"] = new JsonObject {
				["type"] = "file",
				["planId"] = "file-plan",
				["uri"] = new Uri(path).AbsoluteUri,
			},
		});
	}

	// Real agents name a touched file relative to their working directory; the client resolves it.
	private void RelativeLocation() => Update(new JsonObject {
		["sessionUpdate"] = "tool_call",
		["toolCallId"] = "relative",
		["title"] = "Edit file",
		["kind"] = "edit",
		["status"] = "completed",
		["locations"] = new JsonArray(new JsonObject { ["path"] = "sample.txt", ["line"] = 3 }),
	});

	private void ExternalFilePlanDocument() {
		string directory = Directory.CreateDirectory(
			Path.Combine(Environment.CurrentDirectory, "..", $"{Path.GetFileName(Environment.CurrentDirectory)}-external")).FullName;
		string path = Path.Combine(directory, "outside-plan.md");
		File.WriteAllText(path, "# Outside plan");
		Update(new JsonObject {
			["sessionUpdate"] = "plan_update",
			["plan"] = new JsonObject {
				["type"] = "file",
				["planId"] = "external-file-plan",
				["uri"] = new Uri(path).AbsoluteUri,
			},
		});
	}

	private void RemovePlan(string planId) => Update(new JsonObject {
		["sessionUpdate"] = "plan_removed",
		["planId"] = planId,
	});

	// Shipping agents mirror one mode axis in both configOptions and the legacy modes block.
	private JsonObject Setup() {
		var setup = SetupCore();
		if (_fakeMode == "collaboration-mode") {
			setup.Remove("modes");
			var options = (JsonArray)setup["configOptions"]!;
			options.Insert(0, new JsonObject {
				["id"] = "mode",
				["name"] = "Permissions",
				["category"] = "mode",
				["type"] = "select",
				["currentValue"] = _permissionMode,
				["options"] = new JsonArray(
					new JsonObject { ["value"] = "read-only", ["name"] = "Read Only" },
					new JsonObject { ["value"] = "full-access", ["name"] = "Full Access" }),
			});
			options.Insert(1, new JsonObject {
				["id"] = "collaboration_mode",
				["name"] = "Collaboration Mode",
				["category"] = "collaboration_mode",
				["type"] = "select",
				["currentValue"] = _mode,
				["options"] = new JsonArray(
					new JsonObject { ["value"] = "default", ["name"] = "Default" },
					new JsonObject { ["value"] = "plan", ["name"] = "Plan" }),
			});
			return setup;
		}
		// Agents advertise options per model: effort exists only while beta is selected.
		if (_fakeMode == "model-effort" && _model == "beta") {
			((JsonArray)setup["configOptions"]!).Add(new JsonObject {
				["id"] = "effort",
				["name"] = "Effort",
				["category"] = "thought_level",
				["type"] = "select",
				["currentValue"] = _effort,
				["options"] = new JsonArray(
					new JsonObject { ["value"] = "low", ["name"] = "Low" },
					new JsonObject { ["value"] = "high", ["name"] = "High" }),
			});
			return setup;
		}
		if (_fakeMode != "mirrored-mode") return setup;
		((JsonArray)setup["configOptions"]!).Insert(0, new JsonObject {
			["id"] = "mode",
			["name"] = "Mode",
			["category"] = "mode",
			["type"] = "select",
			["currentValue"] = _mode,
			["options"] = new JsonArray(
				new JsonObject { ["value"] = "default", ["name"] = "Default" },
				new JsonObject { ["value"] = "plan", ["name"] = "Plan" }),
		});
		return setup;
	}

	private JsonObject SetupCore() => new() {
		["configOptions"] = new JsonArray(
			new JsonObject {
				["id"] = "model",
				["name"] = "Model",
				["category"] = "model",
				["type"] = "select",
				["currentValue"] = _model,
				["options"] = new JsonArray(
					new JsonObject {
						["group"] = "stable",
						["name"] = "Stable",
						["options"] = new JsonArray(
							new JsonObject { ["value"] = "alpha", ["name"] = "Alpha" }),
					},
					new JsonObject {
						["group"] = "preview",
						["name"] = "Preview",
						["options"] = new JsonArray(
							new JsonObject { ["value"] = "beta", ["name"] = "Beta" }),
					}),
			},
			new JsonObject {
				["id"] = "fast",
				["name"] = "Fast",
				["category"] = "model_config",
				["type"] = "boolean",
				["currentValue"] = _fast,
			}),
		["modes"] = new JsonObject {
			["currentModeId"] = _mode,
			["availableModes"] = new JsonArray(
				new JsonObject { ["id"] = "default", ["name"] = "Default" },
				new JsonObject { ["id"] = "plan", ["name"] = "Plan" }),
		},
	};

	private static (string Url, string Authorization) RequireMcp(JsonElement parameters) {
		var servers = AcpJson.RequiredArray(parameters, "mcpServers", "session open");
		foreach (var server in servers.EnumerateArray()) {
			if (AcpJson.OptionalString(server, "name") != "weavie" || AcpJson.OptionalString(server, "type") != "http"
				|| !server.TryGetProperty("headers", out var headers)) continue;
			foreach (var header in headers.EnumerateArray()) {
				if (AcpJson.OptionalString(header, "name") == "Authorization"
					&& AcpJson.OptionalString(header, "value") is { } authorization
					&& authorization.StartsWith("Bearer ", StringComparison.Ordinal)) {
					return (AcpJson.RequiredString(server, "url", "weavie MCP server"), authorization);
				}
			}
		}
		throw AcpAdapterException.InvalidParams("Weavie HTTP MCP credentials are missing.");
	}

	private static void RequireStdioMcp(JsonElement parameters) {
		var servers = AcpJson.RequiredArray(parameters, "mcpServers", "session open");
		if (!servers.EnumerateArray().Any(server => AcpJson.OptionalString(server, "name") == "weavie"
			&& AcpJson.OptionalString(server, "type") == "stdio"
			&& AcpJson.OptionalString(server, "command") is { } command
			&& Path.IsPathFullyQualified(command))) {
			throw AcpAdapterException.InvalidParams("Weavie stdio MCP launch is missing.");
		}
	}

	private void RequireSession(JsonElement parameters) {
		string id = AcpJson.RequiredString(parameters, "sessionId", "fake session request");
		if (id != _sessionId || _closed) throw AcpAdapterException.InvalidParams($"Unknown fake session '{id}'.");
	}

	private void Message(string text) => Update(new JsonObject {
		["sessionUpdate"] = "agent_message_chunk",
		["messageId"] = Guid.NewGuid().ToString("N"),
		["content"] = Text(text),
	});

	private void Update(JsonObject update) => Connection().Notify("session/update", new JsonObject {
		["sessionId"] = _sessionId,
		["update"] = update,
	});

	private AcpAgentConnection Connection() =>
		_connection ?? throw new InvalidOperationException("Fake ACP is not attached.");

	private static JsonObject AssistantOnly(JsonObject content) {
		content["annotations"] = new JsonObject { ["audience"] = new JsonArray("assistant") };
		return content;
	}

	private static JsonObject Text(string value) => new() { ["type"] = "text", ["text"] = value };

	private static JsonObject Resource(string uri, string text) => new() {
		["type"] = "resource",
		["resource"] = new JsonObject {
			["uri"] = uri,
			["mimeType"] = "text/plain",
			["text"] = text,
		},
	};

	private void RecordWirePrompt(string method, JsonElement parameters) {
		lock (PromptLogGate) {
			File.AppendAllText(
				StatePath("wire-prompts.jsonl"),
				JsonSerializer.Serialize(new { method, parameters }) + Environment.NewLine);
		}
	}

	// The user's text: assistant-audience blocks are Weavie's context for the model, not the prompt.
	// Each respond-when entry can script its matching prompt, send an update, and attach a provider usage receipt.
	private static readonly Lock RespondWhenGate = new();

	private static JsonNode? TakePromptRule(string text) {
		string rules = Path.Combine(Environment.CurrentDirectory, "respond-when");
		lock (RespondWhenGate) {
			if (!File.Exists(rules)) return null;
			var entries = JsonNode.Parse(File.ReadAllText(rules))!.AsArray();
			for (int i = 0; i < entries.Count; i++) {
				if (!text.Contains(entries[i]!["contains"]!.GetValue<string>(), StringComparison.Ordinal)) continue;
				var entry = entries[i]!;
				entries.RemoveAt(i);
				File.WriteAllText(rules, entries.ToJsonString());
				return entry;
			}
			return null;
		}
	}

	private static string PromptText(JsonElement prompt) =>
		string.Concat(TextBlocks(prompt, assistant: false).Where(text => !IsPreferences(text)));

	// The setting-driven sentences Weavie adds after the user's text, which no scripted prompt should have to spell out.
	private static bool IsPreferences(string? text) => text is { Length: > 0 } && string.IsNullOrWhiteSpace(
		AgentPromptPreferences.Sentences.Aggregate(text, (rest, sentence) => rest.Replace(sentence, "", StringComparison.Ordinal)));

	private static IEnumerable<string?> AssistantContext(JsonElement prompt) => TextBlocks(prompt, assistant: true);

	private static IEnumerable<string?> TextBlocks(JsonElement prompt, bool assistant) => prompt.EnumerateArray()
		.Where(block => AcpJson.OptionalString(block, "type") == "text" && IsAssistantAudience(block) == assistant)
		.Select(block => AcpJson.OptionalString(block, "text"));

	private static bool IsAssistantAudience(JsonElement block) =>
		block.TryGetProperty("annotations", out var annotations)
		&& annotations.TryGetProperty("audience", out var audience)
		&& audience.EnumerateArray().Any(entry => entry.GetString() == "assistant");

	private static string? ResourceUri(JsonElement block) =>
		block.TryGetProperty("resource", out var resource) ? AcpJson.OptionalString(resource, "uri") : null;
}
