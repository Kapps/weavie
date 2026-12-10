using System.Diagnostics;
using System.Text.Json;
using Weavie.Core.Connectors;
using Weavie.Core.Json;
using Weavie.Scripts;

namespace Weavie.Core.Mcp;

// Every tool call is recorded against its grant's call log: tool, command id, outcome, duration and a connector call's
// usage, never arguments.
public sealed partial class McpServer {
	private async Task HandleToolCallAsync(IMcpResponder responder, JsonElement root, string? idRaw, InflightCall call, CancellationToken ct) {
		long started = Stopwatch.GetTimestamp();
		var outcome = new OutcomeResponder(responder);
		var parameters = root.TryGetProperty("params", out var p) ? p : default;
		string tool = parameters.GetStringOrEmpty("name");
		try {
			using var owner = (call.Dispatch with { Activity = tool }).Enter();
			await DispatchToolAsync(outcome, root, idRaw, call, ct).ConfigureAwait(false);
		} catch (ToolUnavailableException ex) {
			await SendToolErrorAsync(outcome, idRaw, ex.Message, ct).ConfigureAwait(false);
		} finally {
			string? command = tool == RunCommandTool && parameters.ValueKind == JsonValueKind.Object && parameters.TryGetProperty("arguments", out var args)
				? args.GetStringOrNull("id")
				: null;
			call.Calls.Record(new ScriptCall(tool, command, outcome.Ok, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds, Spend(call.Usage)));
		}
	}

	private static ScriptCallUsage? Spend(ConnectorUsage? usage) => usage is { Tokens: var tokens } ? new ScriptCallUsage(
		tokens.InputTokens, tokens.OutputTokens, tokens.CachedInputTokens, tokens.CachedWriteTokens,
		usage.Cost is { } cost ? new ScriptCost(cost.Amount, cost.Currency) : null, usage.Model) : null;

	// Ok once the call is answered with a result that is not a tool error.
	private sealed class OutcomeResponder(IMcpResponder inner) : IMcpResponder {
		public bool Ok { get; private set; }

		public object Client => inner.Client;

		public Task SendResultAsync(string? idRaw, string resultJson, CancellationToken ct) {
			Ok = true;
			return inner.SendResultAsync(idRaw, resultJson, ct);
		}

		public Task SendToolErrorResultAsync(string? idRaw, string resultJson, CancellationToken ct) {
			Ok = false;
			return inner.SendToolErrorResultAsync(idRaw, resultJson, ct);
		}

		public Task SendErrorAsync(string? idRaw, int code, string messageText, CancellationToken ct) {
			Ok = false;
			return inner.SendErrorAsync(idRaw, code, messageText, ct);
		}
	}
}
