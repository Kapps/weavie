using System.Text.Json;
using Weavie.Core.Connectors;
using Weavie.Core.Json;
using Weavie.Scripts;

namespace Weavie.Core.Mcp;

// callConnector / listConnectors: one connector tool call through a small helper agent, and the connectors it reaches.
// See docs/specs/token-free-waiting/connector.md.
public sealed partial class McpServer {
	private const string CallConnectorTool = "callConnector";
	private const string ListConnectorsTool = "listConnectors";

	private const string ConnectorToolEntries =
		$$$$"""
          {"name":"{{{{CallConnectorTool}}}}","description":"Call one connector (MCP) tool, such as a claude.ai connector, through a small helper agent, and get the tool's own result. Meant for armed scripts: 'weavie call callConnector <json> | jq -r .result'. You may call it too, for instance once before arming a script, to check the arguments and see the result's shape. Each call is one short model turn on the agent and model the settings inference.defaultProvider, inference.model, inference.effort and inference.fastMode name, and reports its real tokens and cost: with Haiku about $0.0006 and 2 s, while a tool's first call, or the first after the helper sat idle an hour, is about $0.005 and 4 s. The helper runs outside every repository, so it reaches the user's connectors and not a repository's .mcp.json servers. The permission rules in the user's agent settings do not apply to it: Weavie approves only the exact tool and arguments asked for, once, and a call in which the helper starts any other tool fails and is cancelled. The result is JSON: result (the tool's text), otherContent (how many non-text items it returned), usage, cost (null when the agent reports none), provider, model, cold and ms.","inputSchema":{"type":"object","properties":{"tool":{"type":"string","description":"The tool's full name as the helper agent names it: a toolPrefix from listConnectors followed by the tool's name, e.g. mcp__claude_ai_Gmail__search_threads."},"arguments":{"type":"object","description":"The tool's input, passed as given."},"timeLimitSeconds":{"type":"integer","minimum":1,"description":"The deadline for the whole call, connecting included. A connector the helper does not list yet is waited for until it."}},"required":["tool","arguments","timeLimitSeconds"]}},
          {"name":"{{{{ListConnectorsTool}}}}","description":"List the connectors (MCP servers) that callConnector reaches, with no model turn and no tokens: each one's name, state (connected, connecting, needsAuthentication, failed, disabled), the agent's note (an error, or how many tools it serves) and toolPrefix. Tool names can't be listed without a model: a connector's tools are named toolPrefix followed by the tool's own name, as in that connector's documentation or your own tool list.","inputSchema":{"type":"object","properties":{"timeLimitSeconds":{"type":"integer","minimum":1,"description":"The deadline for the listing, starting the helper included."}},"required":["timeLimitSeconds"]},"annotations":{"readOnlyHint":true}}
        """;

	private async Task HandleCallConnectorAsync(IMcpResponder responder, JsonElement args, string? idRaw, InflightCall call, CancellationToken ct) {
		string tool = args.GetStringOrEmpty("tool");
		if (tool.Length == 0 || !args.TryGetProperty("arguments", out var arguments) || arguments.ValueKind != JsonValueKind.Object
			|| ConnectorTimeLimit(args) is not { } limit) {
			await SendToolErrorAsync(responder, idRaw,
				$"{CallConnectorTool} requires 'tool', an 'arguments' object and {TimeLimitRule}.", ct).ConfigureAwait(false);
			return;
		}

		var outcome = await _connectors.CallAsync(new ConnectorCallRequest(tool, arguments.Clone(), limit), ct).ConfigureAwait(false);
		call.Usage = outcome.Usage;
		await (outcome switch {
			ConnectorCallSuccess success => SendToolTextAsync(responder, idRaw, JsonWrite.Object(writer => {
				writer.WriteString("result", success.Result);
				writer.WriteNumber("otherContent", success.OtherContent);
				WriteSpend(writer, success);
			}), ct),
			ConnectorCallFailure { Usage: null } failure => SendToolErrorAsync(responder, idRaw, failure.Detail, ct),
			ConnectorCallFailure failure => SendToolErrorAsync(responder, idRaw,
				failure.Detail + "\n" + JsonWrite.Object(writer => WriteSpend(writer, failure)), ct),
			_ => throw new InvalidOperationException($"Unknown connector outcome {outcome.GetType().Name}."),
		}).ConfigureAwait(false);
	}

	private static void WriteSpend(Utf8JsonWriter writer, ConnectorCallOutcome outcome) {
		if (outcome.Usage is { Tokens: var tokens } usage) {
			writer.WriteStartObject("usage");
			WriteTokens(writer, "inputTokens", tokens.InputTokens);
			WriteTokens(writer, "outputTokens", tokens.OutputTokens);
			WriteTokens(writer, "cachedReadTokens", tokens.CachedInputTokens);
			WriteTokens(writer, "cachedWriteTokens", tokens.CachedWriteTokens);
			WriteTokens(writer, "totalTokens", tokens.TotalTokens);
			writer.WriteEndObject();
			if (usage.Cost is { } cost) {
				writer.WriteStartObject("cost");
				writer.WriteNumber("amount", cost.Amount);
				writer.WriteString("currency", cost.Currency);
				writer.WriteEndObject();
			} else {
				writer.WriteNull("cost");
			}
		} else {
			writer.WriteNull("usage");
			writer.WriteNull("cost");
		}
		writer.WriteString("provider", outcome.Provider);
		writer.WriteString("model", outcome.Usage?.Model ?? "");
		writer.WriteBoolean("cold", outcome.Cold);
		writer.WriteNumber("ms", (long)outcome.Elapsed.TotalMilliseconds);
	}

	private static void WriteTokens(Utf8JsonWriter writer, string name, long? tokens) {
		if (tokens is { } count) writer.WriteNumber(name, count);
		else writer.WriteNull(name);
	}

	private static string TimeLimitRule => $"'timeLimitSeconds' (whole seconds, from 1 to {ArmedScripts.MaxSeconds})";

	private static TimeSpan? ConnectorTimeLimit(JsonElement args) =>
		Seconds(args, "timeLimitSeconds") is { } limit and > 0 and <= ArmedScripts.MaxSeconds ? TimeSpan.FromSeconds(limit) : null;

	private async Task HandleListConnectorsAsync(IMcpResponder responder, JsonElement args, string? idRaw, CancellationToken ct) {
		if (ConnectorTimeLimit(args) is not { } limit) {
			await SendToolErrorAsync(responder, idRaw, $"{ListConnectorsTool} requires {TimeLimitRule}.", ct).ConfigureAwait(false);
			return;
		}
		IReadOnlyList<ConnectorServer> servers;
		try {
			servers = await _connectors.ListAsync(limit, ct).ConfigureAwait(false);
		} catch (ConnectorException ex) {
			await SendToolErrorAsync(responder, idRaw, ex.Message, ct).ConfigureAwait(false);
			return;
		}
		await SendToolTextAsync(responder, idRaw, JsonWrite.Object(writer => {
			writer.WriteStartArray("connectors");
			foreach (var server in servers) {
				writer.WriteStartObject();
				writer.WriteString("name", server.Name);
				writer.WriteString("state", JsonNamingPolicy.CamelCase.ConvertName(server.State.ToString()));
				writer.WriteString("detail", server.Detail);
				writer.WriteString("toolPrefix", server.ToolPrefix);
				writer.WriteEndObject();
			}
			writer.WriteEndArray();
		}), ct).ConfigureAwait(false);
	}
}
