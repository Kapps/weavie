using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Weavie.Core.Agents;
using Weavie.Core.Connectors;
using Weavie.Core.Inference;
using Weavie.Core.Json;

namespace Weavie.AgentClientProtocol;

/// <summary>
/// One helper session, the base or a fork: its endpoint, the turn its traffic goes to, and the running cost the agent
/// reports for it. Every agent request no turn claims is refused.
/// </summary>
internal sealed class AcpConnectorSession {
	private readonly Lock _gate = new();
	private readonly StringBuilder _reply = new();
	private AcpConnectorTurn? _turn;

	private AcpConnectorSession(AcpProcess process) {
		Endpoint = process.OpenEndpoint(OnNotification, OnRequest, static _ => { });
	}

	public AcpSessionEndpoint Endpoint { get; }

	/// <summary>The model the session's profile selected.</summary>
	public string Model { get; private set; } = "";

	/// <summary>The running cost the agent last reported for this session, or null before any.</summary>
	public ConnectorCost? Cost { get; private set; }

	/// <summary>Opens a session through <paramref name="open"/> and applies the profile and the gate mode to it.</summary>
	public static async Task<AcpConnectorSession> OpenAsync(
		AcpProcess process, Func<AcpSessionEndpoint, Task<JsonElement>> open, AcpConnectorProfile profile, CancellationToken ct) {
		var session = new AcpConnectorSession(process);
		session.Endpoint.Open();
		try {
			var setup = await open(session.Endpoint).ConfigureAwait(false);
			var controls = await AcpProfile.ApplyAsync(
				session.Endpoint, profile.AgentName, AcpConfigurationOptions.ReadIfPresent(setup), profile.Profile, ct).ConfigureAwait(false);
			controls = await AcpProfile.SelectModeAsync(session.Endpoint, profile.AgentName, controls, profile.Dialect.GateModeId, ct)
				.ConfigureAwait(false);
			session.Model = AcpConfigurationOptions.Model(controls) ?? "";
			return session;
		} catch {
			await session.Endpoint.CloseAsync().ConfigureAwait(false);
			throw;
		}
	}

	/// <summary>Sends <paramref name="text"/> as a prompt and returns the agent's reply text.</summary>
	public async Task<string> CommandAsync(string text, CancellationToken ct) {
		lock (_gate) _reply.Clear();
		await PromptAsync(text, ct).ConfigureAwait(false);
		lock (_gate) return _reply.ToString();
	}

	/// <summary>Runs one prompt with <paramref name="turn"/> receiving its traffic.</summary>
	public async Task<JsonElement> PromptAsync(AcpConnectorTurn turn, string text, CancellationToken ct) {
		lock (_gate) _turn = turn;
		try {
			return await PromptAsync(text, ct).ConfigureAwait(false);
		} finally {
			lock (_gate) _turn = null;
		}
	}

	private Task<JsonElement> PromptAsync(string text, CancellationToken ct) =>
		Endpoint.RequestAsync("session/prompt", new JsonObject { ["prompt"] = new JsonArray(AcpContent.Text(text)) }, ct);

	private void OnNotification(JsonElement message) {
		if (message.GetStringOrNull("method") != "session/update" || !message.TryGetProperty("params", out var parameters)
			|| !parameters.TryGetProperty("update", out var update)) return;
		AcpConnectorTurn? turn;
		lock (_gate) {
			turn = _turn;
			switch (update.GetStringOrNull("sessionUpdate")) {
				case "usage_update" when AcpUsage.Cost(update) is { } cost:
					Cost = cost;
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
internal sealed record AcpConnectorProfile(string AgentName, InferenceProviderProfile Profile, IConnectorDialect Dialect);
