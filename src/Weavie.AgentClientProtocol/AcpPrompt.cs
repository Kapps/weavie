using System.Text.Json;
using System.Text.Json.Nodes;
using Weavie.Core.Connectors;
using Weavie.Core.Json;
using Weavie.Core.Usage;

namespace Weavie.AgentClientProtocol;

/// <summary>The common ACP prompt transport. Cumulative cost belongs to one continuous provider conversation.</summary>
internal sealed class AcpPrompt {
	private readonly Lock _gate = new();
	private readonly string _stream = Guid.NewGuid().ToString("N");
	private ConnectorCost? _cost;
	private long _sequence;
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

	public void ObserveExternalWork() {
		ModelDispatch? dispatch;
		lock (_gate) dispatch = _active;
		dispatch?.Account.Record(new(Guid.NewGuid().ToString("N"), dispatch.Owner, "Tool execution",
			new("Agent harness", null, "", false), "opaque", null));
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

	public Task<AcpPromptResult> SendAsync(IAcpSessionRequests session, JsonArray prompt, ModelDispatch dispatch, ModelSource source, CancellationToken ct) {
		async Task<AcpPromptResult> Send() {
			(ConnectorCost? Cost, long Sequence, long Reset) before;
			lock (_gate) {
				before = (_cost, _sequence, _reset);
				_active = dispatch;
			}
			bool observed = false;
			try {
				var response = await session.RequestAsync("session/prompt", new JsonObject { ["prompt"] = prompt }, ct).ConfigureAwait(false);
				lock (_gate) {
					observed = _sequence > before.Sequence;
					var delta = observed && _background.Count == 0 && _reset == before.Reset && _cost is { } after
						&& (before.Cost is not null || source.Attributable)
						? after with { Amount = after.Amount - (before.Cost?.Amount ?? 0) } : null;
					return new(response, new(AcpUsage.Read(response), delta, source.Model, null));
				}
			} finally {
				// An unpriced or interrupted prompt breaks this chain of attributable differences.
				lock (_gate) {
					_active = null;
					if (!observed) { _cost = null; _reset++; }
				}
			}
		}
		return dispatch.SendAsync(source with { Conversation = _stream }, Send, result => result.Report);
	}
}

internal sealed record AcpPromptResult(JsonElement Response, ModelReport Report);
