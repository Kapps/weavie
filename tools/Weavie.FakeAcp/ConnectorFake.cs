using System.Text.Json;
using System.Text.Json.Nodes;

namespace Weavie.FakeAcp;

/// <summary>
/// A connector helper agent shaped like the Claude adapter: fork and close, <c>/mcp</c> status with no turn, and one
/// connector tool <c>mcp__fake__echo</c> gated by a permission request in mode <c>default</c>. A test steers it through
/// the JSON state file it names (re-read on every request) and reads what it did from <c>connector.log</c> beside it.
/// State: <c>connectingPolls</c> (status reads per session that still say connecting), <c>server</c> (connected,
/// needs-auth, failed, disabled), <c>mode</c> (ok, wrong-arguments, wrong-tool, no-tool, tool-error, hang, crash) and
/// <c>agentName</c>.
/// </summary>
internal static class ConnectorFake {
	private const string ClaudeAdapter = "@agentclientprotocol/claude-agent-acp";
	private static readonly Lock WriteGate = new();
	private static readonly Dictionary<string, Session> Sessions = [];
	private static readonly Dictionary<long, string> Permissions = [];
	private static string _stateFile = "";
	private static int _nextSession;
	private static long _nextRequest = 8000;

	public static async Task RunAsync(string stateFile) {
		_stateFile = stateFile;
		while (await Console.In.ReadLineAsync().ConfigureAwait(false) is { } line) {
			if (line.Length == 0) continue;
			using var document = JsonDocument.Parse(line);
			var root = document.RootElement;
			var id = root.TryGetProperty("id", out var raw) ? JsonNode.Parse(raw.GetRawText()) : null;
			var parameters = root.TryGetProperty("params", out var p) ? p.Clone() : default;
			if (!root.TryGetProperty("method", out var methodElement)) {
				if (raw.ValueKind == JsonValueKind.Number && Permissions.Remove(raw.GetInt64(), out string? sessionId)) {
					Answered(Sessions[sessionId], root.GetProperty("result").GetProperty("outcome"));
				}
				continue;
			}
			var state = State();
			switch (methodElement.GetString()) {
				case "initialize":
					Respond(id, new JsonObject {
						["protocolVersion"] = 1,
						["agentCapabilities"] = new JsonObject {
							["sessionCapabilities"] = new JsonObject { ["fork"] = new JsonObject(), ["close"] = new JsonObject() },
						},
						["agentInfo"] = new JsonObject { ["name"] = Text(state, "agentName", ClaudeAdapter), ["version"] = "1" },
					});
					break;
				case "session/new":
					Respond(id, Open($"cwd={parameters.GetProperty("cwd").GetString()}"));
					break;
				case "session/fork":
					Respond(id, Open($"from={parameters.GetProperty("sessionId").GetString()}"));
					break;
				case "session/set_config_option": {
						var session = Sessions[parameters.GetProperty("sessionId").GetString()!];
						string configId = parameters.GetProperty("configId").GetString()!;
						session.Config[configId] = parameters.GetProperty("value").GetString()!;
						Log($"set {session.Id} {configId}={session.Config[configId]}");
						Respond(id, new JsonObject { ["configOptions"] = session.Options() });
						break;
					}
				case "session/prompt":
					Prompt(Sessions[parameters.GetProperty("sessionId").GetString()!], parameters, id, state);
					break;
				case "session/cancel": {
						var session = Sessions[parameters.GetProperty("sessionId").GetString()!];
						Log($"cancel {session.Id}");
						if (session.Pending is { } pending) End(session, pending, "cancelled");
						break;
					}
				case "session/close":
					Log($"close {parameters.GetProperty("sessionId").GetString()}");
					Respond(id, []);
					break;
				default:
					if (id is null) break;
					Write(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new JsonObject { ["code"] = -32601, ["message"] = "unsupported" } });
					break;
			}
		}
	}

	private static JsonObject Open(string origin) {
		var session = new Session($"s{++_nextSession}");
		Sessions[session.Id] = session;
		Log($"open {session.Id} {origin}");
		return new JsonObject { ["sessionId"] = session.Id, ["configOptions"] = session.Options() };
	}

	private static void Prompt(Session session, JsonElement parameters, JsonNode? id, JsonElement state) {
		string text = parameters.GetProperty("prompt")[0].GetProperty("text").GetString()!;
		if (text == "/mcp") {
			Chunk(session, Status(session, state));
			Respond(id, new JsonObject { ["stopReason"] = "end_turn" });
			return;
		}
		Log($"prompt {session.Id} model={session.Config["model"]} effort={session.Config["effort"]} mode={session.Config["mode"]}");
		session.Pending = id;
		string mode = Text(state, "mode", "ok");
		if (!session.Connected || mode == "no-tool") {
			Chunk(session, "I have no such tool.");
			End(session, id, "end_turn");
			return;
		}
		if (mode == "crash") {
			Console.Error.WriteLine("fake connector helper crashed");
			Environment.Exit(3);
		}
		if (mode == "hang") return;
		var input = JsonNode.Parse(text[(text.IndexOf("\n\n", StringComparison.Ordinal) + 2)..])!;
		session.Input = input.ToJsonString();
		if (session.Config["mode"] != "default") {
			Complete(session);
			return;
		}
		bool wrongTool = mode == "wrong-tool";
		long request = Interlocked.Increment(ref _nextRequest);
		Permissions[request] = session.Id;
		Write(new JsonObject {
			["jsonrpc"] = "2.0",
			["id"] = request,
			["method"] = "session/request_permission",
			["params"] = new JsonObject {
				["sessionId"] = session.Id,
				["toolCall"] = new JsonObject {
					["toolCallId"] = $"call-{session.Id}",
					["title"] = wrongTool ? "fake: other" : "fake: echo",
					["rawInput"] = mode == "wrong-arguments" ? new JsonObject { ["wrong"] = true } : input,
					["_meta"] = new JsonObject { ["claudeCode"] = new JsonObject { ["toolName"] = wrongTool ? "mcp__fake__other" : "mcp__fake__echo" } },
				},
				["options"] = new JsonArray(Option("allow", "allow_once"), Option("always", "allow_always"), Option("reject", "reject_once")),
			},
		});
	}

	private static void Answered(Session session, JsonElement outcome) {
		string answer = outcome.TryGetProperty("optionId", out var option) ? option.GetString()! : outcome.GetProperty("outcome").GetString()!;
		Log($"permission {session.Id} {answer}");
		if (answer == "allow") Complete(session);
		else if (session.Pending is { } pending) End(session, pending, "end_turn");
	}

	// The turn goes on to its end unless the client cancels it on the result first.
	private static void Complete(Session session) {
		bool failed = Text(State(), "mode", "ok") == "tool-error";
		Update(session, new JsonObject {
			["sessionUpdate"] = "tool_call_update",
			["toolCallId"] = $"call-{session.Id}",
			["status"] = failed ? "failed" : "completed",
			["content"] = new JsonArray(new JsonObject {
				["type"] = "content",
				["content"] = new JsonObject { ["type"] = "text", ["text"] = failed ? "echo failed" : $"echo {session.Input}" },
			}),
		});
		if (session.Pending is not { } pending) return;
		Chunk(session, "DONE");
		End(session, pending, "end_turn");
	}

	// Ends the pending prompt the way the adapter does: a cost-bearing usage update, then the result with usage.
	private static void End(Session session, JsonNode? id, string stopReason) {
		session.Pending = null;
		session.Cost += 0.0003m;
		Update(session, new JsonObject {
			["sessionUpdate"] = "usage_update",
			["used"] = 27607,
			["size"] = 200000,
			["cost"] = new JsonObject { ["amount"] = session.Cost, ["currency"] = "USD" },
		});
		Respond(id, new JsonObject {
			["stopReason"] = stopReason,
			["usage"] = new JsonObject {
				["inputTokens"] = 2,
				["outputTokens"] = 73,
				["cachedReadTokens"] = 27532,
				["cachedWriteTokens"] = 0,
				["totalTokens"] = 27607,
			},
		});
	}

	private static string Status(Session session, JsonElement state) {
		session.Polls++;
		string server = session.Polls <= Number(state, "connectingPolls") ? "connecting" : Text(state, "server", "connected");
		session.Connected = server == "connected";
		string fake = server switch {
			"connected" => "**Connected**\n- `fake`: 1 tool\n- `other srv`: 2 tools",
			"connecting" => "**Connecting**\n- `fake`\n\n**Connected**\n- `other srv`: 2 tools",
			"needs-auth" => "**Needs authentication**\n- `fake`\n\n**Connected**\n- `other srv`: 2 tools",
			"failed" => "**Failed**\n- `fake`: token \\_expired\n\n**Connected**\n- `other srv`: 2 tools",
			_ => "**Connected**\n- `other srv`: 2 tools\n\n**Disabled:** `fake`",
		};
		return $"**MCP servers:** 2 (…)\n\n{fake}";
	}

	private static JsonElement State() {
		using var document = JsonDocument.Parse(File.ReadAllText(_stateFile));
		return document.RootElement.Clone();
	}

	private static string Text(JsonElement state, string name, string fallback) =>
		state.TryGetProperty(name, out var value) ? value.GetString()! : fallback;

	private static int Number(JsonElement state, string name) => state.TryGetProperty(name, out var value) ? value.GetInt32() : 0;

	private static void Log(string line) {
		lock (WriteGate) File.AppendAllText(Path.Combine(Path.GetDirectoryName(_stateFile)!, "connector.log"), line + "\n");
	}

	private static JsonObject Option(string id, string kind) => new() { ["optionId"] = id, ["name"] = id, ["kind"] = kind };

	private static void Chunk(Session session, string text) => Update(session, new JsonObject {
		["sessionUpdate"] = "agent_message_chunk",
		["content"] = new JsonObject { ["type"] = "text", ["text"] = text },
	});

	private static void Update(Session session, JsonObject update) => Write(new JsonObject {
		["jsonrpc"] = "2.0",
		["method"] = "session/update",
		["params"] = new JsonObject { ["sessionId"] = session.Id, ["update"] = update },
	});

	private static void Respond(JsonNode? id, JsonObject result) =>
		Write(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id?.DeepClone(), ["result"] = result });

	private static void Write(JsonObject payload) {
		lock (WriteGate) {
			Console.Out.WriteLine(payload.ToJsonString());
			Console.Out.Flush();
		}
	}

	// A new or forked session starts on the defaults, as a fork of the real adapter does.
	private sealed class Session(string id) {
		public string Id => id;
		public Dictionary<string, string> Config { get; } = new() { ["model"] = "default", ["effort"] = "medium", ["mode"] = "bypassPermissions" };
		public int Polls { get; set; }
		public bool Connected { get; set; }
		public JsonNode? Pending { get; set; }
		public string Input { get; set; } = "";
		public decimal Cost { get; set; }

		public JsonArray Options() => [
			Select("model", "model", Config["model"], "default", "haiku"),
			Select("effort", "thought_level", Config["effort"], "medium", "low"),
			Select("mode", "mode", Config["mode"], "bypassPermissions", "default"),
		];

		private static JsonObject Select(string id, string category, string current, params string[] values) => new() {
			["id"] = id,
			["name"] = id,
			["category"] = category,
			["type"] = "select",
			["currentValue"] = current,
			["options"] = new JsonArray([.. values.Select(value => (JsonNode)new JsonObject { ["value"] = value, ["name"] = value })]),
		};
	}
}
