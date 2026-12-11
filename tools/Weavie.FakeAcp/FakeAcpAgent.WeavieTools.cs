using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Weavie.Core.Commands;
using Weavie.Core.Mcp;

namespace Weavie.FakeAcp;

// `mcp:<tool>:<arguments json>` calls that tool on Weavie's session HTTP MCP server, as a real ACP agent would, and
// reports the tool's reply as a message: `<tool>: <reply>`, or `<tool> failed: <reply>`.
internal sealed partial class FakeAcpAgent {
	private const string WeavieToolPrefix = "mcp:";
	private const string WorkflowAnswerPrefix = "answer-workflow:";
	private (string Url, string Authorization)? _weavieMcp;

	[GeneratedRegex(@"^\[Weavie workflow\] Run (?<run>\S+) .*?Weavie is asking the user question (?<question>[0-9]+):")]
	private static partial Regex WorkflowAnswerAddress();

	private async Task AnswerWorkflowAsync(JsonElement prompt, string answer, CancellationToken ct) {
		var address = AssistantContext(prompt).OfType<string>()
			.Select(block => WorkflowAnswerAddress().Match(block)).SingleOrDefault(match => match.Success);
		if (address is null) {
			Message("runCommand failed: This turn has no workflow question to answer.");
			return;
		}
		var args = JsonNode.Parse(answer)!.AsObject();
		args["run"] = address.Groups["run"].Value;
		args["question"] = int.Parse(address.Groups["question"].Value, CultureInfo.InvariantCulture);
		var command = new JsonObject { ["id"] = CoreCommands.WorkflowAnswer, ["args"] = args };
		await CallWeavieToolAsync(McpServer.RunCommandTool, command.ToJsonString(), ct).ConfigureAwait(false);
	}

	private async Task CallWeavieToolAsync(string tool, string arguments, CancellationToken ct) {
		var (text, failed) = await PostWeavieToolAsync(tool, arguments, ct).ConfigureAwait(false);
		Message((failed ? $"{tool} failed: " : $"{tool}: ") + text);
	}

	private async Task<(string Text, bool Failed)> PostWeavieToolAsync(string tool, string argumentsJson, CancellationToken ct) {
		var (url, authorization) = _weavieMcp ?? throw new InvalidOperationException("No Weavie MCP server was offered.");
		var request = new JsonObject {
			["jsonrpc"] = "2.0",
			["id"] = 1,
			["method"] = "tools/call",
			["params"] = new JsonObject { ["name"] = tool, ["arguments"] = JsonNode.Parse(argumentsJson) },
		};
		using var client = new HttpClient();
		using var message = new HttpRequestMessage(HttpMethod.Post, url) {
			Content = new StringContent(request.ToJsonString(), Encoding.UTF8, "application/json"),
		};
		message.Headers.Authorization = AuthenticationHeaderValue.Parse(authorization);
		using var response = await client.SendAsync(message, ct).ConfigureAwait(false);
		response.EnsureSuccessStatusCode();
		// The reply is an event stream; its last event is the call's response.
		string events = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
		string data = events.Split('\n').Last(line => line.StartsWith("data: ", StringComparison.Ordinal))[6..];
		using var reply = JsonDocument.Parse(data);
		var result = reply.RootElement.GetProperty("result");
		string text = result.GetProperty("content")[0].GetProperty("text").GetString() ?? string.Empty;
		return (text, result.TryGetProperty("isError", out var error) && error.GetBoolean());
	}
}
