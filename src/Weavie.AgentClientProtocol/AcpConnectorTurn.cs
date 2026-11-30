using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Weavie.Core.Connectors;
using Weavie.Core.Json;

namespace Weavie.AgentClientProtocol;

/// <summary>
/// One connector call on one helper session: waits for the tool's connector, prompts, allows exactly the asked-for
/// call once and takes the result from the stream.
/// </summary>
internal sealed class AcpConnectorTurn {
	private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(100);
	private readonly AcpConnectorSession _session;
	private readonly AcpConnectorProfile _profile;
	private readonly ConnectorCallRequest _request;
	private readonly Lock _gate = new();
	private readonly StringBuilder _reply = new();
	private string? _allowed;
	private string? _refused;
	private readonly bool _cancelAtResult;
	private (string Text, int Other, bool Failed)? _result;

	// A fork's turn is cancelled at the result; the base's runs to its end, so the conversation every fork copies is whole.
	public AcpConnectorTurn(AcpConnectorSession session, AcpConnectorProfile profile, ConnectorCallRequest request, bool inBase) {
		_session = session;
		_profile = profile;
		_request = request;
		_cancelAtResult = !inBase;
	}

	/// <summary>Whether the model asked for the tool itself, so the agent has found it.</summary>
	public bool Found { get; private set; }

	/// <summary>Runs the call to <paramref name="limit"/>; a cancelled <paramref name="caller"/> cancels the turn and throws.</summary>
	public async Task<ConnectorCallOutcome> RunAsync(bool cold, CancellationToken limit, CancellationToken caller) {
		await ReadyAsync(limit, caller).ConfigureAwait(false);
		var before = _session.Cost;
		JsonElement prompt;
		try {
			prompt = await _session.PromptAsync(this, Prompt(), limit).ConfigureAwait(false);
		} catch (OperationCanceledException) {
			await _session.Endpoint.CancelAsync().ConfigureAwait(false);
			throw;
		}
		var usage = AcpUsage.Read(prompt) is { } tokens ? new ConnectorUsage(tokens, Spent(before), _session.Model) : null;
		lock (_gate) {
			return _result switch {
				{ Failed: false } result => new ConnectorCallSuccess { Result = result.Text, OtherContent = result.Other, Usage = usage, Cold = cold },
				{ } failed => Failure(failed.Text, usage, cold),
				null when _refused is { } refused => Failure(refused, usage, cold),
				null => Failure($"The helper model did not call the tool: {_reply.ToString().Trim()}", usage, cold),
			};
		}
	}

	private static ConnectorCallFailure Failure(string detail, ConnectorUsage? usage, bool cold) =>
		new() { Detail = detail, Usage = usage, Cold = cold };

	/// <summary>The call's time limit in seconds, as its errors name it.</summary>
	public static string Seconds(ConnectorCallRequest request) => request.TimeLimit.TotalSeconds.ToString("0.#", CultureInfo.InvariantCulture);

	private async Task ReadyAsync(CancellationToken limit, CancellationToken caller) {
		string name = _profile.AgentName;
		while (true) {
			var servers = await _profile.Dialect.StatusAsync(_session, limit).ConfigureAwait(false);
			var server = servers.Where(candidate => _request.Tool.StartsWith(candidate.ToolPrefix, StringComparison.Ordinal))
				.MaxBy(candidate => candidate.ToolPrefix.Length)
				?? throw new ConnectorException($"No connector serves '{_request.Tool}'. Connected: "
					+ string.Join(", ", servers.Where(candidate => candidate.State == ConnectorState.Connected).Select(candidate => candidate.Name)) + ".");
			switch (server.State) {
				case ConnectorState.Connected: return;
				case ConnectorState.NeedsAuthentication: throw new ConnectorException($"Connector '{server.Name}' needs sign-in in {name}.");
				case ConnectorState.Failed: throw new ConnectorException($"Connector '{server.Name}' failed: {server.Detail} in {name}.");
				case ConnectorState.Disabled: throw new ConnectorException($"Connector '{server.Name}' is disabled in {name}.");
			}
			try {
				await Task.Delay(Poll, limit).ConfigureAwait(false);
			} catch (OperationCanceledException) {
				caller.ThrowIfCancellationRequested();
				throw new ConnectorException($"Connector '{server.Name}' was still connecting after {Seconds(_request)} s.");
			}
		}
	}

	private string Prompt() =>
		$"Call the tool `{_request.Tool}` exactly once with exactly the JSON input below, copied verbatim. "
		+ "Call no other tool. When it returns, reply DONE.\n\n" + _request.Arguments.GetRawText();

	/// <summary>Answers a permission request: allow once only for the exact tool and input, otherwise reject and cancel.</summary>
	public JsonObject OnPermission(JsonElement parameters) {
		var toolCall = parameters.TryGetProperty("toolCall", out var call) ? call : default;
		bool target = toolCall.ValueKind == JsonValueKind.Object && _profile.Dialect.IsTarget(toolCall, _request.Tool);
		bool same = target && toolCall.TryGetProperty("rawInput", out var input) && JsonElement.DeepEquals(input, _request.Arguments);
		var allow = same ? AcpPermissionOptions.AllowOnce(parameters) : null;
		lock (_gate) {
			Found |= target;
			if (allow is not null && _allowed is null) {
				_allowed = toolCall.GetStringOrNull("toolCallId");
				return allow;
			}
			string title = toolCall.GetStringOrNull("title") ?? "an unnamed tool";
			_refused ??= same
				? $"{_profile.AgentName} offered no one-time approval for {title}; Weavie refused it."
				: $"The helper model tried {title} with different {(target ? "arguments" : "tool")}; Weavie refused it.";
		}
		_ = _session.Endpoint.CancelAsync();
		return same ? AcpContent.Cancelled() : AcpPermissionOptions.Reject(parameters);
	}

	/// <summary>Collects the reply and takes the allowed call's result, cancelling the turn once it arrives.</summary>
	public void OnUpdate(JsonElement update) {
		lock (_gate) {
			switch (update.GetStringOrNull("sessionUpdate")) {
				case "agent_message_chunk" when update.TryGetProperty("content", out var content):
					_reply.Append(content.GetStringOrEmpty("text"));
					return;
				case "tool_call_update" when _allowed is not null && _result is null
					&& update.GetStringOrNull("toolCallId") == _allowed
					&& update.GetStringOrNull("status") is ("completed" or "failed") and var status:
					_result = Content(update, status == "failed");
					break;
				default:
					return;
			}
		}
		if (_cancelAtResult) _ = _session.Endpoint.CancelAsync();
	}

	private static (string, int, bool) Content(JsonElement update, bool failed) {
		var text = new StringBuilder();
		int other = 0;
		if (update.TryGetProperty("content", out var items) && items.ValueKind == JsonValueKind.Array) {
			foreach (var item in items.EnumerateArray()) {
				if (item.TryGetProperty("content", out var inner) && inner.GetStringOrNull("type") == "text") {
					text.Append(inner.GetStringOrEmpty("text"));
				} else {
					other++;
				}
			}
		}
		return (text.ToString(), other, failed);
	}

	// The agent reports a session's running cost, so a turn's cost is the rise across it.
	private ConnectorCost? Spent(ConnectorCost? before) =>
		_session.Cost is { } after ? after with { Amount = after.Amount - (before?.Amount ?? 0) } : null;
}
