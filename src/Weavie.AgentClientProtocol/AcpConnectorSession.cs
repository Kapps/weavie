using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Weavie.Core.Agents;
using Weavie.Core.Connectors;
using Weavie.Core.Inference;
using Weavie.Core.Json;
using Weavie.Core.Usage;

namespace Weavie.AgentClientProtocol;

/// <summary>
/// One helper session, the base or a fork: its endpoint, the turn its traffic goes to, and the running cost the agent
/// reports for it. Every agent request no turn claims is refused. A prompt the caller gave up on keeps its turn until the
/// agent answers it, so its late traffic never reaches the next one.
/// </summary>
internal sealed class AcpConnectorSession {
	private readonly Lock _gate = new();
	private readonly StringBuilder _reply = new();
	private AcpConnectorTurn? _turn;

	private readonly AcpPrompt _prompt = new();
	private bool _used;
	private readonly string _provider;

	private AcpConnectorSession(AcpProcess process, string provider, bool fork) {
		_provider = provider;
		_used = fork;
		Endpoint = process.OpenEndpoint(OnNotification, OnRequest, static _ => { });
	}

	public AcpSessionEndpoint Endpoint { get; }

	/// <summary>The model the session's profile selected.</summary>
	public string Model { get; private set; } = "";

	/// <summary>Once the agent has answered every prompt sent so far; never faults.</summary>
	public Task Settled { get; private set; } = Task.CompletedTask;

	/// <summary>
	/// Opens a session through <paramref name="open"/> and applies the profile and the gate mode to it. A caller that
	/// gives up leaves the session to close once its opening settles.
	/// </summary>
	public static async Task<AcpConnectorSession> OpenAsync(
		AcpProcess process, Func<AcpSessionEndpoint, Task<JsonElement>> open, AcpConnectorProfile profile, bool fork, CancellationToken ct) {
		var session = new AcpConnectorSession(process, profile.Provider, fork);
		session.Endpoint.Open();
		try {
			var setup = await open(session.Endpoint).WaitAsync(ct).ConfigureAwait(false);
			var controls = await AcpProfile.ApplyAsync(
				session.Endpoint, profile.AgentName, AcpConfigurationOptions.ReadIfPresent(setup), profile.Profile, ct).ConfigureAwait(false);
			controls = await AcpProfile.SelectModeAsync(session.Endpoint, profile.AgentName, controls, profile.Dialect.GateModeId, ct)
				.ConfigureAwait(false);
			// In any other mode a connector call could run with no request to approve it.
			if (controls.FirstOrDefault(control => control.Category == "mode")?.Value is var mode && mode != profile.Dialect.GateModeId) {
				throw new ConnectorException(
					$"{profile.AgentName} reports mode '{mode}' after Weavie set '{profile.Dialect.GateModeId}', so it would not ask before each tool; nothing was called.");
			}
			session.Model = InferenceControlAxes.Model(controls)?.Value ?? "";
			return session;
		} catch {
			_ = session.Endpoint.CloseAsync();
			throw;
		}
	}

	/// <summary>Sends <paramref name="text"/> as a prompt and returns the agent's reply text.</summary>
	public async Task<string> ReadStatusAsync(string text, CancellationToken ct) {
		lock (_gate) _reply.Clear();
		await Send(null, text).WaitAsync(ct).ConfigureAwait(false);
		lock (_gate) return _reply.ToString();
	}

	/// <summary>Runs one prompt with <paramref name="turn"/> receiving its traffic until the agent answers it.</summary>
	public Task<AcpPromptResult> PromptAsync(AcpConnectorTurn turn, string text, CancellationToken ct) => Send(turn, text).WaitAsync(ct);

	private Task<AcpPromptResult> Send(AcpConnectorTurn? turn, string text) {
		lock (_gate) _turn = turn;
		bool fresh = !_used;
		_used = true;
		var blocks = new JsonArray(AcpContent.Text(text));
		var source = new ModelSource(_provider, Model);
		var settled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		Settled = settled.Task;
		return RunAsync();

		async Task<AcpPromptResult> RunAsync() {
			try {
				var result = await (turn is null
					? _prompt.ReadConnectorStatusAsync(Endpoint, blocks, ModelDispatch.Caller, source, fresh, CancellationToken.None)
					: _prompt.SendAsync(Endpoint, blocks, ModelDispatch.Caller, source, fresh, CancellationToken.None)).ConfigureAwait(false);
				if (result.Local) _used = !fresh;
				return result;
			} finally {
				lock (_gate) if (_turn == turn) _turn = null;
				settled.SetResult();
			}
		}
	}

	private void OnNotification(JsonElement message) {
		if (message.GetStringOrNull("method") != "session/update" || !message.TryGetProperty("params", out var parameters)
			|| !parameters.TryGetProperty("update", out var update)) return;
		AcpConnectorTurn? turn;
		lock (_gate) {
			turn = _turn;
			switch (update.GetStringOrNull("sessionUpdate")) {
				case "tool_call" or "async_task_spawned": _prompt.ObserveExternalWork(); break;
				case "subagent_spawned": _prompt.ObserveSubagent(_provider); break;
				case "usage_update":
					_prompt.Observe(update);
					break;
				case "agent_message_chunk" when turn is null && update.TryGetProperty("content", out var content):
					_reply.Append(content.GetStringOrEmpty("text"));
					break;
			}
		}
		turn?.OnUpdate(update);
	}

	private void OnRequest(AcpClientRequest request) {
		AcpConnectorTurn? turn;
		lock (_gate) turn = _turn;
		var answer = request.Method == "session/request_permission" && turn is not null
			? turn.OnPermission(request.Parameters)
			: null;
		_ = answer is null
			? Endpoint.RespondErrorAsync(request, -32601, AcpJsonRpcWire.NotServed(request.Method), null)
			: Endpoint.RespondAsync(request, answer);
	}
}

/// <summary>What every helper session is set to: the agent's name for errors, the inference profile, and the dialect.</summary>
internal sealed record AcpConnectorProfile(string Provider, string AgentName, InferenceProviderProfile Profile, IConnectorDialect Dialect);
