using System.Text.Json;
using System.Text.Json.Nodes;
using Weavie.Core.Agents;
using Weavie.Core.Inference;
using Weavie.Core.Json;
using Weavie.Core.Usage;

namespace Weavie.AgentClientProtocol;

internal sealed partial class AcpTransientConnection {
	private JsonElement _setup;
	private readonly AcpPrompt _prompt = new();
	private bool _used;
	private List<AgentControlAxis> _controls = [];
	private bool _legacyMode;

	/// <summary>The agent's own id of the open session.</summary>
	public string SessionId { get; private set; } = "";

	/// <summary>The controls the open session advertises now, its mode included.</summary>
	public IReadOnlyList<AgentControlAxis> Controls => _controls;

	internal static JsonObject InitializeParameters() => new() {
		["protocolVersion"] = 1,
		["clientCapabilities"] = new JsonObject { ["session"] = SessionCapabilities() },
		["clientInfo"] = ClientInfo("1"),
	};

	internal static JsonObject SessionCapabilities() =>
		new() { ["configOptions"] = new JsonObject { ["boolean"] = new JsonObject() } };

	internal static JsonObject ClientInfo(string version) =>
		new() { ["name"] = "weavie", ["title"] = "Weavie", ["version"] = version };

	public Task<JsonElement> InitializeAsync(CancellationToken ct) => RequestAsync("initialize", InitializeParameters(), ct);

	public Task<JsonElement> OpenSessionAsync(string workspace, CancellationToken ct) => OpenSessionAsync(workspace, [], ct);

	public async Task<JsonElement> OpenSessionAsync(string workspace, JsonArray mcpServers, CancellationToken ct) {
		var setup = await RequestAsync("session/new", AcpContent.Session(Path.GetFullPath(workspace), mcpServers), ct).ConfigureAwait(false);
		SessionId = RequiredString(setup, "sessionId");
		return Opened(setup);
	}

	/// <summary>Continues the session <paramref name="sessionId"/> an earlier process made, as <paramref name="features"/> allow.</summary>
	public async Task RestoreSessionAsync(string workspace, string sessionId, JsonArray mcpServers, AcpAgentFeatures features, CancellationToken ct) {
		if (!features.Resume && !features.Load) throw new AcpProtocolException($"{Definition.Name} cannot continue a conversation in a new process.");
		var parameters = AcpContent.Session(Path.GetFullPath(workspace), mcpServers);
		parameters["sessionId"] = SessionId = sessionId;
		_used = true;
		Opened(await RequestAsync(features.Resume ? "session/resume" : "session/load", parameters, ct).ConfigureAwait(false));
	}

	private JsonElement Opened(JsonElement setup) {
		_setup = setup;
		_controls = [.. AcpConfigurationOptions.ReadIfPresent(setup)];
		// Agents mirror the mode in both places; the config option owns it, and only an agent without one takes session/set_mode.
		_legacyMode = _controls.All(control => control.Id != "mode")
			&& setup.TryGetProperty("modes", out var modes) && modes.ValueKind == JsonValueKind.Object;
		if (_legacyMode) _controls.Add(AcpConfigurationOptions.LegacyMode(setup.GetProperty("modes")));
		return setup;
	}

	/// <summary>Sets <paramref name="axis"/> to <paramref name="value"/>; throws <see cref="AgentControlException"/> naming what is advertised when it isn't.</summary>
	public async Task SetControlAsync(string axis, string value, CancellationToken ct) {
		if (AcpConfigurationOptions.Unadvertised(Definition.Name, _controls, axis, value) is { } unadvertised) throw new AgentControlException(unadvertised);
		var control = _controls.First(candidate => candidate.Id == axis);
		if (control.Value == value) return;
		var mode = _legacyMode ? _controls.First(candidate => candidate.Id == "mode") : null;
		if (control == mode) {
			await RequestAsync("session/set_mode", new JsonObject { ["sessionId"] = SessionId, ["modeId"] = value }, ct).ConfigureAwait(false);
			mode = mode with { Value = value, ValueLabel = mode.Options.First(option => option.Id == value).Label };
			_controls = [.. _controls.Where(candidate => candidate.Id != "mode")];
		} else {
			var parameters = AcpConfigurationOptions.SetParameters(control, value);
			parameters["sessionId"] = SessionId;
			_controls = [.. AcpConfigurationOptions.ReadRequired(
				await RequestAsync("session/set_config_option", parameters, ct).ConfigureAwait(false),
				"The ACP configuration response is missing configOptions.")];
		}
		if (mode is not null) _controls.Add(mode);
	}

	public async Task<IReadOnlyList<AgentControlAxis>> ApplyProfileAsync(InferenceProviderProfile profile, CancellationToken ct) {
		_controls = [.. await AcpProfile.ApplyAsync(new SessionRequests(this), Definition.Name, AcpConfigurationOptions.ReadIfPresent(_setup), profile, ct).ConfigureAwait(false)];
		return _controls;
	}

	public async Task<(string StopReason, JsonElement Response)> PromptAsync(JsonArray prompt, CancellationToken ct) {
		bool fresh = !_used;
		_used = true;
		var response = await _prompt.SendAsync(new SessionRequests(this), prompt, ModelDispatch.Caller,
			new(Definition.Id, InferenceControlAxes.Model(_controls)?.Value), fresh, ct).ConfigureAwait(false);
		return (RequiredString(response.Response, "stopReason"), response.Response);
	}

	public void ListenReply(Action<long, string, JsonElement> onRequest, Action<string> append, Action toolCall) =>
		Listen(onRequest, (method, parameters) => {
			if (method != "session/update" || parameters.ValueKind != JsonValueKind.Object
				|| parameters.GetStringOrNull("sessionId") != SessionId || !parameters.TryGetProperty("update", out var update)) return;
			switch (update.GetStringOrNull("sessionUpdate")) {
				case "agent_message_chunk" when update.TryGetProperty("content", out var content):
					if (content.GetStringOrNull("text") is { } text) append(text);
					break;
				case "tool_call": _prompt.ObserveExternalWork(); toolCall(); break;
				case "async_task_spawned": _prompt.ObserveExternalWork(); break;
				case "subagent_spawned": _prompt.ObserveSubagent(Definition.Id); break;
				case "usage_update": _prompt.Observe(update); break;
			}
		});

	private sealed class SessionRequests(AcpTransientConnection connection) : IAcpSessionRequests {
		public Task<JsonElement> RequestAsync(string method, JsonObject parameters, CancellationToken ct) {
			parameters["sessionId"] = connection.SessionId;
			return connection.RequestAsync(method, parameters, ct);
		}
	}

	private static string RequiredString(JsonElement value, string property) =>
		value.TryGetProperty(property, out var result) && result.ValueKind == JsonValueKind.String
			&& result.GetString() is { Length: > 0 } text
				? text
				: throw new AcpProtocolException($"The ACP response is missing '{property}'.");
}
