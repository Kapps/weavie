using System.Text.Json;
using System.Text.Json.Nodes;
using Weavie.Core.Connectors;
using Weavie.Core.Json;
using Weavie.Core.Usage;

namespace Weavie.AgentClientProtocol;

/// <summary>The common ACP prompt transport. Cumulative cost belongs to one continuous provider conversation.</summary>
internal sealed class AcpPrompt {
	private readonly Lock _gate = new();
	private ConnectorCost? _cost;
	private long _sequence;
	private long _externalWork;
	private long _reset;
	private readonly HashSet<string> _background = [];

	// A conversation-wide price cannot identify the share incurred by a concurrent producer.
	public void ObserveBackground(string kind, JsonElement update) {
		bool task = kind.StartsWith("async_task", StringComparison.Ordinal);
		string? id = update.GetStringOrNull(task ? "asyncTaskId" : "subagentSessionId");
		if (id is null) return;
		bool running = kind.EndsWith("_spawned", StringComparison.Ordinal) || update.GetStringOrNull("state") is "running" or "paused";
		lock (_gate) {
			string key = (task ? "task/" : "child/") + id;
			if (running ? _background.Add(key) : _background.Remove(key)) {
				_reset++;
				_cost = null;
			}
		}
	}
	private ModelDispatch? _active;

	/// <summary>A tool or background task ran; it proves the prompt was not local but spends no model tokens itself.</summary>
	public void ObserveExternalWork() {
		lock (_gate) _externalWork++;
	}

	/// <summary>A subagent's model work is outside the turn's reported usage, so it is an unreported share.</summary>
	public void ObserveSubagent(string provider) {
		ModelDispatch? dispatch;
		lock (_gate) { dispatch = _active; _externalWork++; }
		dispatch?.Account.Record(new(Guid.NewGuid().ToString("N"), dispatch.Owner, "Subagent", new(provider, null), "opaque", null));
	}

	public void Observe(JsonElement update) {
		if (AcpUsage.Cost(update) is not { } reading) return;
		lock (_gate) {
			if (_background.Count != 0) return;
			if (_cost is { } old && (old.Currency != reading.Currency || old.Amount > reading.Amount)) _reset++;
			_cost = reading;
			_sequence++;
		}
	}

	/// <summary>Sends a prompt. <paramref name="freshCost"/> says the conversation has spent nothing before it.</summary>
	public Task<AcpPromptResult> SendAsync(IAcpSessionRequests session, JsonArray prompt, ModelDispatch dispatch, ModelSource source, bool freshCost, CancellationToken ct) =>
		SendCoreAsync(session, prompt, dispatch, source, freshCost, false, ct);

	// The connector dialect's status operation is local. Any model or tool evidence overrides that contract.
	public Task<AcpPromptResult> ReadConnectorStatusAsync(IAcpSessionRequests session, JsonArray prompt, ModelDispatch dispatch, ModelSource source, bool freshCost, CancellationToken ct) =>
		SendCoreAsync(session, prompt, dispatch, source, freshCost, true, ct);

	private Task<AcpPromptResult> SendCoreAsync(IAcpSessionRequests session, JsonArray prompt, ModelDispatch dispatch, ModelSource source, bool freshCost, bool statusRead, CancellationToken ct) {
		async Task<AcpPromptResult> Send() {
			(ConnectorCost? Cost, long Sequence, long Reset, long ExternalWork) before;
			lock (_gate) {
				before = (_cost, _sequence, _reset, _externalWork);
				_active = dispatch;
			}
			bool observed = false;
			bool local = false;
			try {
				var response = await session.RequestAsync("session/prompt", new JsonObject { ["prompt"] = prompt }, ct).ConfigureAwait(false);
				lock (_gate) {
					observed = _sequence > before.Sequence;
					var delta = observed && _background.Count == 0 && _reset == before.Reset && _cost is { } after
						&& (before.Cost is not null || freshCost)
						? after with { Amount = after.Amount - (before.Cost?.Amount ?? 0) } : null;
					var tokens = AcpUsage.Read(response);
					local = statusRead && response.GetStringOrNull("stopReason") == "end_turn" && tokens is null
						&& !observed && _externalWork == before.ExternalWork && _reset == before.Reset;
					return new(response, new(tokens, delta, source.Model, null), local);
				}
			} finally {
				// An unpriced or interrupted prompt breaks this chain of attributable differences.
				lock (_gate) {
					_active = null;
					if (!observed && !local) { _cost = null; _reset++; }
				}
			}
		}
		return dispatch.SendAsync(source, Send, result => result.Local ? null : result.Report);
	}
}

internal sealed record AcpPromptResult(JsonElement Response, ModelReport Report, bool Local);
