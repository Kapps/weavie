using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Weavie.Core.Connectors;
using Weavie.Core.Json;

namespace Weavie.AgentClientProtocol;

/// <summary>
/// One connector call on one helper session: prompts, allows exactly the asked-for call once and takes the result from
/// the stream. Any tool the stream shows running that Weavie did not allow, other than the agent's own tool lookup,
/// fails the call and cancels the turn at once. Once the turn is cancelled, past its deadline, has refused a request or
/// has its result, it rejects every later permission request; a request after the result is a refusal, and a refusal
/// fails the call even after a result.
/// </summary>
internal sealed class AcpConnectorTurn {
	private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(100);
	private readonly AcpConnectorSession _session;
	private readonly AcpConnectorProfile _profile;
	private readonly ConnectorCallRequest _request;
	private readonly Lock _gate = new();
	private readonly StringBuilder _reply = new();
	private readonly HashSet<string> _lookups = new(StringComparer.Ordinal);
	private readonly Dictionary<string, string> _titles = new(StringComparer.Ordinal);
	private bool _approved;
	private bool _admissionClosed;
	private string _allowed = "";
	private string? _refused;
	private string? _unapproved;
	private readonly bool _cancelAtResult;
	private readonly CancellationToken _limit;
	private (string Text, int Other, bool Failed)? _result;

	/// <summary>
	/// A fork's turn is cancelled at the result; the base's runs to its end, so the conversation every fork copies is
	/// whole. Admission closes the instant <paramref name="limit"/> is cancelled, before any of its callbacks run.
	/// </summary>
	public AcpConnectorTurn(AcpConnectorSession session, AcpConnectorProfile profile, ConnectorCallRequest request, bool inBase, CancellationToken limit) {
		_session = session;
		_profile = profile;
		_request = request;
		_cancelAtResult = !inBase;
		_limit = limit;
	}

	/// <summary>Whether the model asked for the tool itself, so the agent has found it.</summary>
	public bool Found { get; private set; }

	/// <summary>Runs the call to the turn's limit; a cancelled limit cancels the turn and throws.</summary>
	public async Task<ConnectorCallOutcome> RunAsync(bool cold) {
		var before = _session.Cost;
		JsonElement prompt;
		try {
			prompt = await _session.PromptAsync(this, Prompt(), _limit).ConfigureAwait(false);
		} catch (OperationCanceledException) {
			// The cancel is not awaited: an agent that stopped reading must not hold the caller past its deadline.
			CloseAndCancel();
			throw;
		}
		var usage = AcpUsage.Read(prompt) is { } tokens ? new ConnectorUsage(tokens, Spent(before), _session.Model) : null;
		lock (_gate) {
			_admissionClosed = true;
			return _result switch {
				_ when _unapproved is { } unapproved => Failure(unapproved, usage, cold),
				_ when _refused is { } refused => Failure(refused, usage, cold),
				{ Failed: false } result => new ConnectorCallSuccess { Result = result.Text, OtherContent = result.Other, Usage = usage, Cold = cold },
				{ } failed => Failure(failed.Text, usage, cold),
				null => Failure($"The helper model did not call the tool: {_reply.ToString().Trim()}", usage, cold),
			};
		}
	}

	// Closes permission admission, then cancels the turn without waiting for the write.
	private void CloseAndCancel() {
		lock (_gate) _admissionClosed = true;
		_ = _session.Endpoint.CancelAsync();
	}

	private static ConnectorCallFailure Failure(string detail, ConnectorUsage? usage, bool cold) =>
		new() { Detail = detail, Usage = usage, Cold = cold };

	/// <summary>A time limit in seconds, as errors name it.</summary>
	public static string Seconds(TimeSpan limit) => limit.TotalSeconds.ToString("0.#", CultureInfo.InvariantCulture);

	/// <summary>
	/// Waits until <paramref name="status"/> reports the tool's connector connected, polling to <paramref name="limit"/>.
	/// A claude.ai connector is listed only once the agent has fetched it, so a tool no listed connector serves is waited
	/// for to the deadline like one still connecting.
	/// </summary>
	public static async Task ReadyAsync(AcpConnectorProfile profile, ConnectorCallRequest request,
		Func<CancellationToken, Task<IReadOnlyList<ConnectorServer>>> status, CancellationToken limit, CancellationToken caller) {
		string name = profile.AgentName;
		string? waiting = null;
		while (true) {
			try {
				var servers = await status(limit).ConfigureAwait(false);
				var server = servers.Where(candidate => request.Tool.StartsWith(candidate.ToolPrefix, StringComparison.Ordinal))
					.MaxBy(candidate => candidate.ToolPrefix.Length);
				switch (server?.State) {
					case ConnectorState.Connected: return;
					case ConnectorState.NeedsAuthentication: throw new ConnectorException($"Connector '{server.Name}' needs sign-in in {name}.");
					case ConnectorState.Failed: throw new ConnectorException($"Connector '{server.Name}' failed: {server.Detail} in {name}.");
					case ConnectorState.Disabled: throw new ConnectorException($"Connector '{server.Name}' is disabled in {name}.");
				}
				waiting = server is null
					? $"No connector serves '{request.Tool}' after {Seconds(request.TimeLimit)} s. Connected: "
						+ string.Join(", ", servers.Where(candidate => candidate.State == ConnectorState.Connected).Select(candidate => candidate.Name)) + "."
					: $"Connector '{server.Name}' was still connecting after {Seconds(request.TimeLimit)} s.";
				await Task.Delay(Poll, limit).ConfigureAwait(false);
			} catch (OperationCanceledException) when (waiting is not null && limit.IsCancellationRequested && !caller.IsCancellationRequested) {
				// The deadline names the last status seen, whether it lands in the delay or in the next status read.
				throw new ConnectorException(waiting);
			}
		}
	}

	private string Prompt() =>
		$"Call the tool `{_request.Tool}` exactly once with exactly the JSON input below, copied verbatim. "
		+ "Call no other tool. When it returns, reply DONE.\n\n" + _request.Arguments.GetRawText();

	/// <summary>
	/// Answers a permission request: allow once, and only once, for the exact tool and input under a tool call id while
	/// admission is open; otherwise reject, record the refusal, and cancel a turn not already ending.
	/// </summary>
	public JsonObject OnPermission(JsonElement parameters) {
		var toolCall = parameters.TryGetProperty("toolCall", out var call) ? call : default;
		bool target = _profile.Dialect.ToolName(toolCall) == _request.Tool;
		bool same = target && toolCall.TryGetProperty("rawInput", out var input) && JsonElement.DeepEquals(input, _request.Arguments);
		string id = toolCall.ValueKind == JsonValueKind.Object ? toolCall.GetStringOrEmpty("toolCallId") : "";
		var allow = same && id.Length > 0 ? AcpPermissionOptions.AllowOnce(parameters) : null;
		string title = Title(toolCall);
		lock (_gate) {
			Found |= target;
			// Closed admission means the turn was cancelled or has its result, so it is already ending.
			if (_admissionClosed || _limit.IsCancellationRequested) {
				_refused ??= $"{_profile.AgentName} asked to run {title} once the call was over; Weavie refused it.";
				return AcpPermissionOptions.Reject(parameters);
			}
			if (allow is not null && !_approved) {
				_approved = true;
				_allowed = id;
				return allow;
			}
			_refused ??= !same ? $"The helper model tried {title} with different {(target ? "arguments" : "tool")}; Weavie refused it."
				: id.Length == 0 ? $"{_profile.AgentName} asked to run {title} with no tool call id; Weavie refused it."
				: _approved ? $"The helper model tried {title} a second time; Weavie refused it."
				: $"{_profile.AgentName} offered no one-time approval for {title}; Weavie refused it.";
		}
		CloseAndCancel();
		return same ? AcpContent.Cancelled() : AcpPermissionOptions.Reject(parameters);
	}

	/// <summary>
	/// Collects the reply and takes the allowed call's result, cancelling the turn once it arrives or as soon as a tool
	/// Weavie did not allow is seen. The asked-for tool may announce itself before its permission request.
	/// </summary>
	public void OnUpdate(JsonElement update) {
		lock (_gate) {
			string id = update.GetStringOrEmpty("toolCallId");
			if (update.GetStringOrNull("sessionUpdate") == "tool_call") _titles[id] = Title(update);
			switch (update.GetStringOrNull("sessionUpdate")) {
				case "agent_message_chunk" when update.TryGetProperty("content", out var content):
					_reply.Append(content.GetStringOrEmpty("text"));
					return;
				case "tool_call" when id.Length > 0 && IsLookup(update):
					_lookups.Add(id);
					return;
				case "tool_call" or "tool_call_update" when _approved && id == _allowed: {
						string? status = update.GetStringOrNull("status");
						if (_result is not null || status is not ("completed" or "failed")) return;
						_result = Content(update, status == "failed");
						_admissionClosed = true;
						if (!_cancelAtResult) return;
						break;
					}
				case "tool_call" when _profile.Dialect.ToolName(update) == _request.Tool && update.GetStringOrNull("status") is null or "pending":
					return;
				// An update under an id the agent announced as its lookup is that lookup, whatever else it names.
				case "tool_call_update" when _lookups.Contains(id) || update.GetStringOrNull("status") is not ("in_progress" or "completed" or "failed"):
					return;
				case "tool_call" or "tool_call_update":
					_unapproved ??= $"The helper agent started {_titles.GetValueOrDefault(id) ?? Title(update)}, which Weavie did not allow; Weavie cancelled the call.";
					break;
				default:
					return;
			}
		}
		CloseAndCancel();
	}

	private bool IsLookup(JsonElement update) => _profile.Dialect.ToolName(update) is { } tool && _profile.Dialect.IsToolLookup(tool);

	private string Title(JsonElement toolCall) =>
		(toolCall.ValueKind == JsonValueKind.Object ? toolCall.GetStringOrNull("title") : null) ?? _profile.Dialect.ToolName(toolCall) ?? "an unnamed tool";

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
