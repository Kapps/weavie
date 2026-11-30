using System.IO.Pipes;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Weavie.Core.Hooks;
using Weavie.Fakes;

// Fake `claude` for integration tests. Weavie spawns it in place of the real CLI (via the claude.path
// setting), so a journey through the whole stack stays deterministic and spends no model usage. With no
// script it just prints a banner and stays alive (a healthy child for the terminal supervisor); a script
// file named by WEAVIE_FAKE_CLAUDE_SCRIPT drives Weavie's MCP + hook seams step by step.

string? mcpConfigPath = ArgValue(args, "--mcp-config");
string? scriptPath = Environment.GetEnvironmentVariable("WEAVIE_FAKE_CLAUDE_SCRIPT");

if (ArgValue(args, "--input-format") == "stream-json") {
	// The control handshake Weavie reads Claude's model catalog from; no model turn runs.
	string request = await Console.In.ReadLineAsync().ConfigureAwait(false) ?? "";
	using var initialize = JsonDocument.Parse(request);
	string id = initialize.RootElement.GetProperty("request_id").GetString()!;
	Console.Out.WriteLine("{\"type\":\"control_response\",\"response\":{\"subtype\":\"success\",\"request_id\":\"" + id
		+ "\",\"response\":{\"fast_mode_state\":\"off\",\"models\":["
		+ "{\"value\":\"default\",\"displayName\":\"Default (recommended)\"},"
		+ "{\"value\":\"opus\",\"displayName\":\"Fake Opus\",\"description\":\"For hard work\",\"supportedEffortLevels\":[\"low\",\"high\",\"max\"],\"supportsFastMode\":true},"
		+ "{\"value\":\"haiku\",\"displayName\":\"Fake Haiku\",\"description\":\"For quick answers\",\"supportedEffortLevels\":[\"low\",\"high\"]}"
		+ "]}}}");
	return 0;
}

if (args.Contains("--print", StringComparer.Ordinal)) {
	// A "needsDetail" run answers the way the model does for a draft that names no task: vague until the
	// draft the query carries grows past a handful of words.
	string? mode = Environment.GetEnvironmentVariable("WEAVIE_FAKE_CLAUDE_INFERENCE");
	string query = await Console.In.ReadToEndAsync().ConfigureAwait(false);
	// A chapter plan numbers its files. A "workflow" run answers from its staged file once any hold file is gone.
	if (mode == "workflow" && query.Contains("\n===== file 1: ", StringComparison.Ordinal)) {
		while (File.Exists("inference-hold")) await Task.Delay(50).ConfigureAwait(false);
		Console.Out.WriteLine("{\"is_error\":false,\"structured_output\":"
			+ await File.ReadAllTextAsync("inference-answer.json").ConfigureAwait(false) + "}");
		return 0;
	}
	// A decision asks for one probability per choice. A "workflow" run answers from its staged file; the other
	// answering modes are unsure of every choice, so nothing built on the answer acts on it.
	if (mode is "workflow" or "success" or "needsDetail" && query.Contains("\"choices\":", StringComparison.Ordinal)) {
		string answer;
		if (mode == "workflow") {
			await InferenceReceipt.WriteAsync(Environment.CurrentDirectory, query).ConfigureAwait(false);
			if (File.Exists("inference-reject")) return 7;
			answer = File.Exists("inference-answer.json")
				? await File.ReadAllTextAsync("inference-answer.json").ConfigureAwait(false)
				: "{\"accept\":1,\"revise\":0}";
		} else {
			var labels = Regex.Matches(query, "\"label\":\"([^\"]+)\"").Select(match => match.Groups[1].Value).Distinct();
			answer = JsonSerializer.Serialize(labels.Select((label, i) => (label, i)).ToDictionary(choice => choice.label, choice => 0.3 / (choice.i + 1)));
		}
		Console.Out.WriteLine("{\"is_error\":false,\"structured_output\":" + answer + "}");
		return 0;
	}
	bool vague = mode == "needsDetail"
		&& Draft(query)
			.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length < 20;
	if (mode is "success" or "needsDetail" or "workflow") {
		const string boundary = "Input JSON:\n";
		int inputStart = query.IndexOf(boundary, StringComparison.Ordinal);
		if (inputStart >= 0) {
			using var input = JsonDocument.Parse(query[(inputStart + boundary.Length)..]);
			if (input.RootElement.TryGetProperty("regions", out var regions)) {
				Console.Out.WriteLine(JsonSerializer.Serialize(new {
					is_error = false,
					session_id = "fake-inference",
					structured_output = new {
						regions = regions.EnumerateArray().Select(region => new {
							id = region.GetProperty("id").GetInt32(),
							text = "// revised by the fake",
						}),
					},
				}));
				return 0;
			}
		}

		Console.Out.WriteLine("{\"is_error\":false,\"session_id\":\"fake-inference\","
			+ "\"structured_output\":{\"branch\":" + (vague ? "\"\"" : "\"fix/mobile-branch-inference\"")
			+ ",\"needsMoreDetail\":" + (vague ? "true" : "false") + "}}");
		return 0;
	}
	return 7;
}

// The banner doubles as the startup marker a test can wait for in the claude pane.
Emit("ready");

// A session's opening turn arrives as the positional prompt argument (never as keystrokes), so echoing it
// lets a full-stack test see that the prompt the user typed reached the agent.
if (PositionalPrompt(args) is { } openingTurn) {
	Emit($"prompt {openingTurn}");
}

if (!string.IsNullOrEmpty(scriptPath) && File.Exists(scriptPath)) {
	try {
		await RunScriptAsync(scriptPath, mcpConfigPath).ConfigureAwait(false);
	} catch (Exception ex) {
		Emit($"error: {ex.GetType().Name}: {ex.Message}");
	}
}

await BlockOnStdinAsync().ConfigureAwait(false);
return 0;

// Reads the draft an inference query carries out of its JSON input block.
static string Draft(string stdin) {
	const string key = "\"prompt\":\"";
	int start = stdin.IndexOf(key, StringComparison.Ordinal);
	if (start < 0) {
		return string.Empty;
	}

	int value = start + key.Length;
	int end = stdin.IndexOf('"', value);
	return end < 0 ? string.Empty : stdin[value..end];
}

// Writes a marker to the PTY (so it shows in the claude pane) and, when WEAVIE_FAKE_CLAUDE_LOG is set, to
// that file too — the file is the only channel a test can read directly (the PTY is base64 over the bridge).
static void Emit(string line) {
	Console.Out.Write($"weavie-fake-claude {line}\r\n");
	Console.Out.Flush();
	Log(line);
}

static void Log(string line) {
	string? log = Environment.GetEnvironmentVariable("WEAVIE_FAKE_CLAUDE_LOG");
	if (!string.IsNullOrEmpty(log)) {
		// Every session in a test spawns its own fake-claude process against the same shared log path, so
		// concurrent appends are expected. File.AppendAllText opens for exclusive write on Windows (only
		// FileShare.Read), so a second process racing this one throws "being used by another process" —
		// that dropped hook write is what made the two-sessions notification test flake on Windows CI.
		using var stream = new FileStream(log, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
		using var writer = new StreamWriter(stream);
		writer.Write(line + "\n");
	}
}

// Runs each step of the script in order, reusing one authenticated socket per server for the run.
static async Task RunScriptAsync(string scriptPath, string? mcpConfigPath) {
	// Tests can't know the throwaway workspace path when they author the script, so let them write
	// {{WORKSPACE}} and resolve it here to the directory the pane (hence this process) was launched in.
	string text = (await File.ReadAllTextAsync(scriptPath).ConfigureAwait(false))
		.Replace("{{WORKSPACE}}", Directory.GetCurrentDirectory().Replace("\\", "\\\\"), StringComparison.Ordinal);
	using var doc = JsonDocument.Parse(text);
	ClientWebSocket? mcp = null;
	ClientWebSocket? ideMcp = null;
	int nextId = 1;
	try {
		foreach (var step in doc.RootElement.EnumerateArray()) {
			string op = step.GetProperty("op").GetString() ?? "";
			switch (op) {
				case "print":
					Console.Out.Write(step.GetProperty("text").GetString());
					Console.Out.Flush();
					break;
				case "sleep":
					await Task.Delay(step.GetProperty("ms").GetInt32()).ConfigureAwait(false);
					break;
				case "waitFile": {
						// Blocks until the test creates the named signal file, so a script can sequence a step after a
						// user action deterministically. No deadline for the same reason as ReceiveAsync: the driving
						// test fails on its own assertion, and teardown kills this process.
						string path = step.GetProperty("path").GetString()!;
						while (!File.Exists(path)) {
							await Task.Delay(50).ConfigureAwait(false);
						}

						Emit($"waitFile -> {path}");
						break;
					}
				case "waitInput": {
						// Blocks until a submitted line typed into the PTY contains "text" — how Weavie delivers a turn to a
						// running TUI — so a script can act after Weavie sends it. No deadline, as with waitFile.
						string expected = step.GetProperty("text").GetString()!;
						string line;
						do {
							line = await ReadInputLineAsync().ConfigureAwait(false);
						} while (!line.Contains(expected, StringComparison.Ordinal));

						Emit($"input {line}");
						break;
					}
				case "edit":
					await File.WriteAllTextAsync(step.GetProperty("path").GetString()!, step.GetProperty("content").GetString()).ConfigureAwait(false);
					Emit($"edit -> {step.GetProperty("path").GetString()}");
					break;
				case "hook":
					await SendHookAsync(step.GetProperty("request").GetRawText()).ConfigureAwait(false);
					break;
				case "mcp": {
						// "server":"ide" reaches the IDE server (openDiff/openFile); default is the registry server
						// (settings/commands) advertised via --mcp-config.
						bool ide = step.TryGetProperty("server", out var s) && s.GetString() == "ide";
						var conn = ide
							? (ideMcp ??= await ConnectIdeAsync(() => nextId++).ConfigureAwait(false))
							: (mcp ??= await ConnectMcpAsync(mcpConfigPath, () => nextId++).ConfigureAwait(false));
						string tool = step.GetProperty("tool").GetString()!;
						string argsJson = step.TryGetProperty("args", out var a) ? a.GetRawText() : "{}";
						string reply = await CallToolAsync(conn, nextId++, tool, argsJson).ConfigureAwait(false);
						if (tool == "openDiff") {
							ApplyKeptDiff(argsJson, reply);
						}

						break;
					}
				default:
					Emit($"unknown op: {op}");
					break;
			}
		}
	} finally {
		foreach (var sock in new[] { mcp, ideMcp }) {
			if (sock is not null) {
				await sock.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", CancellationToken.None).ConfigureAwait(false);
				sock.Dispose();
			}
		}
	}
}

// One submitted line of PTY input: everything up to a carriage return or newline.
static async Task<string> ReadInputLineAsync() {
	StringBuilder line = new();
	char[] buffer = new char[1];
	while (await Console.In.ReadAsync(buffer.AsMemory()).ConfigureAwait(false) == 1) {
		if (buffer[0] is '\r' or '\n') {
			if (line.Length > 0) return line.ToString();
			continue;
		}

		line.Append(buffer[0]);
	}

	throw new EndOfStreamException("Input closed before the expected line arrived.");
}

// Connects to the registry MCP server named in the --mcp-config file, replicating its headers verbatim
// (the token lives there), then performs the MCP initialize handshake.
static async Task<ClientWebSocket> ConnectMcpAsync(string? mcpConfigPath, Func<int> nextId) {
	if (string.IsNullOrEmpty(mcpConfigPath) || !File.Exists(mcpConfigPath)) {
		throw new InvalidOperationException($"--mcp-config not found: {mcpConfigPath}");
	}

	using var cfg = JsonDocument.Parse(await File.ReadAllTextAsync(mcpConfigPath).ConfigureAwait(false));
	var server = cfg.RootElement.GetProperty("mcpServers").EnumerateObject().First().Value;
	string url = server.GetProperty("url").GetString()!;

	var ws = new ClientWebSocket();
	ws.Options.AddSubProtocol("mcp"); // real claude offers protocols:["mcp"] on every ws transport
	if (server.TryGetProperty("headers", out var headers)) {
		foreach (var header in headers.EnumerateObject()) {
			ws.Options.SetRequestHeader(header.Name, header.Value.GetString());
		}
	}

	await HandshakeAsync(ws, url, nextId, "mcp").ConfigureAwait(false);
	return ws;
}

// Connects to the IDE MCP server (openDiff/openFile): port from CLAUDE_CODE_SSE_PORT, token from the IDE
// lock file Weavie wrote under the (possibly redirected) Claude config dir.
static async Task<ClientWebSocket> ConnectIdeAsync(Func<int> nextId) {
	string port = Environment.GetEnvironmentVariable("CLAUDE_CODE_SSE_PORT")
		?? throw new InvalidOperationException("CLAUDE_CODE_SSE_PORT not set");
	string configDir = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR")
		?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");
	string lockPath = Path.Combine(configDir, "ide", $"{port}.lock");
	string token = await ReadIdeTokenAsync(lockPath).ConfigureAwait(false);

	var ws = new ClientWebSocket();
	ws.Options.AddSubProtocol("mcp");
	ws.Options.SetRequestHeader("x-claude-code-ide-authorization", token);
	await HandshakeAsync(ws, $"ws://127.0.0.1:{port}/", nextId, "ide").ConfigureAwait(false);
	return ws;
}

// Weavie writes the IDE lock (carrying the auth token) only after its IDE server has bound — which can lag the
// pane launch. Wait for the lock to appear and parse, so a script that opens a diff on launch no longer needs to
// guess a sleep. The lock is written after the server is listening, so its presence also means the WS is up.
// Fails loudly if it never shows rather than hanging forever.
static async Task<string> ReadIdeTokenAsync(string lockPath) {
	var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(20);
	while (true) {
		if (File.Exists(lockPath)) {
			try {
				using var lockDoc = JsonDocument.Parse(await File.ReadAllTextAsync(lockPath).ConfigureAwait(false));
				if (lockDoc.RootElement.TryGetProperty("authToken", out var t) && t.GetString() is { } token) {
					return token;
				}
			} catch (Exception ex) when (ex is IOException or JsonException) {
				// Present but mid-write (incomplete JSON) — retry until the server finishes writing it.
			}
		}
		if (DateTime.UtcNow > deadline) {
			throw new InvalidOperationException($"IDE lock never appeared: {lockPath}");
		}
		await Task.Delay(100).ConfigureAwait(false);
	}
}

static async Task HandshakeAsync(ClientWebSocket ws, string url, Func<int> nextId, string label) {
	using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
	await ws.ConnectAsync(new Uri(url), cts.Token).ConfigureAwait(false);
	await SendAsync(ws, $"{{\"jsonrpc\":\"2.0\",\"id\":{nextId()},\"method\":\"initialize\",\"params\":{{\"protocolVersion\":\"2025-03-26\",\"capabilities\":{{}},\"clientInfo\":{{\"name\":\"fake-claude\",\"version\":\"1.0\"}}}}}}").ConfigureAwait(false);
	await ReceiveAsync(ws).ConfigureAwait(false);
	await SendAsync(ws, "{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}").ConfigureAwait(false);
	Emit($"{label} connected");
}

// Sends one tools/call and reads frames until ITS response (matching id) arrives — the server also pushes
// notifications (e.g. selection_changed) on the same socket, which must be skipped, not mistaken for the
// reply. Real claude does the same demultiplexing; misreading a notification ends the script early, closes
// the socket while the real reply is pending, and never applies a kept diff.
static async Task<string> CallToolAsync(ClientWebSocket ws, int id, string tool, string argsJson) {
	await SendAsync(ws, $"{{\"jsonrpc\":\"2.0\",\"id\":{id},\"method\":\"tools/call\",\"params\":{{\"name\":\"{tool}\",\"arguments\":{argsJson}}}}}").ConfigureAwait(false);
	while (true) {
		string reply = await ReceiveAsync(ws).ConfigureAwait(false);
		using var parsed = JsonDocument.Parse(reply);
		if (parsed.RootElement.TryGetProperty("id", out var replyId)
			&& replyId.ValueKind == JsonValueKind.Number && replyId.GetInt32() == id) {
			Emit($"{tool} -> {reply}");
			return reply;
		}

		Emit($"{tool} (skipped notification) {reply}");
	}
}

// Mirrors real claude's side of the openDiff contract: a FILE_SAVED reply means the user kept the proposal
// and CLAUDE writes the final contents (the second content item) to disk — the IDE never writes. Without
// this, "keep" leaves the file untouched and the editor waits forever for a write that never comes.
static void ApplyKeptDiff(string argsJson, string reply) {
	using var args = JsonDocument.Parse(argsJson);
	using var parsed = JsonDocument.Parse(reply);
	if (!parsed.RootElement.TryGetProperty("result", out var result)
		|| !result.TryGetProperty("content", out var content)
		|| content.ValueKind != JsonValueKind.Array || content.GetArrayLength() < 2) {
		return;
	}

	var items = content.EnumerateArray().ToArray();
	if (items[0].GetProperty("text").GetString() != "FILE_SAVED") {
		return; // rejected — nothing to write
	}

	string path = args.RootElement.GetProperty("new_file_path").GetString()!;
	File.WriteAllText(path, items[1].GetProperty("text").GetString());
	Emit($"openDiff KEEP wrote {path}");
}

static async Task SendAsync(ClientWebSocket ws, string json) =>
	await ws.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, CancellationToken.None).ConfigureAwait(false);

// No receive deadline: an openDiff reply legitimately waits on the user's Keep/Reject, which under a loaded
// test runner can take arbitrarily long — a cap here turns a slow click into a fake-claude crash (and a
// supervisor restart that replays the script mid-test). A reply that truly never comes fails the driving
// test on its own assertion, and teardown kills this process.
static async Task<string> ReceiveAsync(ClientWebSocket ws) {
	byte[] buffer = new byte[64 * 1024];
	using var ms = new MemoryStream();
	WebSocketReceiveResult result;
	do {
		result = await ws.ReceiveAsync(buffer, CancellationToken.None).ConfigureAwait(false);
		ms.Write(buffer, 0, result.Count);
	}
	while (!result.EndOfMessage);
	return Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
}

// Dials Weavie's hook bridge directly over the named pipe (the same path the real relay uses), sending
// one framed hook request and echoing the decision — reusing Weavie.Core's wire helpers.
static async Task SendHookAsync(string requestJson) {
	string? pipe = Environment.GetEnvironmentVariable(HookProtocol.PipeEnvVar);
	if (string.IsNullOrEmpty(pipe)) {
		throw new InvalidOperationException($"{HookProtocol.PipeEnvVar} not set");
	}

	using var client = new NamedPipeClientStream(
		".", pipe, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
	await client.ConnectAsync(5000).ConfigureAwait(false);
	await HookProtocol.WriteFramedAsync(client, Encoding.UTF8.GetBytes(requestJson), CancellationToken.None).ConfigureAwait(false);
	byte[] decision = await HookProtocol.ReadFramedAsync(client, CancellationToken.None).ConfigureAwait(false) ?? [];
	Emit($"hook -> {Encoding.UTF8.GetString(decision)}");
}

// Reads stdin until the PTY closes, so the process lives like an interactive TUI (the supervisor expects a
// long-lived child) and exits cleanly only when Weavie tears the pane down. Each typed line goes to the log only,
// so a test can see what reached the agent without the pane echoing it.
static async Task BlockOnStdinAsync() {
	using var stdin = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8);
	var line = new StringBuilder();
	char[] buffer = new char[1024];
	int read;
	while ((read = await stdin.ReadAsync(buffer).ConfigureAwait(false)) > 0) {
		foreach (char c in buffer.AsSpan(0, read)) {
			if (c is not ('\r' or '\n')) {
				line.Append(c);
			} else if (line.Length > 0) {
				Log($"input {line}");
				line.Clear();
			}
		}
	}
}

// The first argument that is neither a flag nor a flag's value — every flag Weavie passes takes one value.
static string? PositionalPrompt(string[] args) {
	for (int i = 0; i < args.Length; i++) {
		if (args[i].StartsWith('-')) {
			i++;
			continue;
		}

		return args[i];
	}

	return null;
}

static string? ArgValue(string[] args, string name) {
	int i = Array.IndexOf(args, name);
	return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
}
