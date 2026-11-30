using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

// One registry tool call from an armed script: stdout is the tool's text, the exit code says how the call went.
internal static class ScriptCli {
	private const int Succeeded = 0;
	private const int ToolError = 1;
	private const int UsageError = 2;
	private const int Unreachable = 3;
	private const int ProtocolError = 4;

	private const string Usage = """
		usage: weavie call <tool> [<json> | -]   call a Weavie tool; '-' reads the arguments from stdin, {} by default
		       weavie run <command-id> [<json>]  run a Weavie command with optional arguments
		""";

	public static async Task<int> RunAsync(string[] args) {
		string? url = RegistryHttp.Environment("WEAVIE_MCP_URL");
		string? token = RegistryHttp.Environment("WEAVIE_MCP_TOKEN");
		if (url is null || token is null) return Fail(UsageError, "weavie runs inside a Weavie armed script, which sets WEAVIE_MCP_URL and WEAVIE_MCP_TOKEN.");
		JsonObject? call;
		try {
			call = Call(args);
		} catch (JsonException ex) {
			return Fail(UsageError, $"Invalid JSON arguments: {ex.Message}");
		}
		if (call is null) return Fail(UsageError, Usage);

		string message = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "tools/call", ["params"] = call }.ToJsonString();
		try {
			using var client = RegistryHttp.CreateClient();
			using var response = await RegistryHttp.PostAsync(client, url, token, message, null, CancellationToken.None).ConfigureAwait(false);
			if (!response.IsSuccessStatusCode) return Fail(Unreachable, $"Weavie refused the call: {(int)response.StatusCode} {response.ReasonPhrase}.");
			await foreach (string data in RegistryHttp.EventsAsync(response, CancellationToken.None).ConfigureAwait(false)) {
				if (await AnswerAsync(data).ConfigureAwait(false) is { } exit) return exit;
			}
			return Fail(Unreachable, "Weavie ended the call without answering.");
		} catch (Exception ex) when (ex is HttpRequestException or IOException) {
			return Fail(Unreachable, $"Weavie can't be reached: {ex.Message}");
		} catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) {
			return Fail(ProtocolError, $"Weavie's answer couldn't be read: {ex.Message}");
		}
	}

	// The tools/call params the command line asks for, or null for a usage error.
	private static JsonObject? Call(string[] args) {
		if (args.Length is < 2 or > 3) return null;
		JsonObject? Arguments() => args.Length == 3 ? JsonNode.Parse(args[2] == "-" ? Console.In.ReadToEnd() : args[2]) as JsonObject
			?? throw new JsonException("The arguments must be a JSON object.") : null;
		return args[0] switch {
			"call" => new JsonObject { ["name"] = args[1], ["arguments"] = Arguments() ?? [] },
			"run" => new JsonObject { ["name"] = "runCommand", ["arguments"] = new JsonObject { ["id"] = args[1], ["args"] = Arguments() } },
			_ => null,
		};
	}

	// The exit code once the event is the call's answer; null for any other event, such as progress.
	private static async Task<int?> AnswerAsync(string data) {
		using var document = JsonDocument.Parse(data);
		var root = document.RootElement;
		if (!root.TryGetProperty("id", out _)) return null;
		if (root.TryGetProperty("error", out var error)) return Fail(ProtocolError, error.GetProperty("message").GetString() ?? "JSON-RPC error");
		var result = root.GetProperty("result");
		string text = string.Join('\n', result.GetProperty("content").EnumerateArray()
			.Where(item => item.TryGetProperty("text", out _)).Select(item => item.GetProperty("text").GetString()));
		if (result.TryGetProperty("isError", out var isError) && isError.GetBoolean()) return Fail(ToolError, text);
		using var stdout = Console.OpenStandardOutput();
		await stdout.WriteAsync(Encoding.UTF8.GetBytes(text)).ConfigureAwait(false);
		return Succeeded;
	}

	private static int Fail(int exit, string message) {
		Console.Error.WriteLine(message);
		return exit;
	}
}
