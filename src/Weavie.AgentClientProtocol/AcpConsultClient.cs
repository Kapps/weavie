using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Weavie.Core.Agents;
using Weavie.Core.Inference;
using Weavie.Core.Json;
using Weavie.Core.Mcp;

namespace Weavie.AgentClientProtocol;

/// <summary>
/// One transient ACP process that works with no pane: it collects the reply after the last tool call and answers each
/// permission request itself, since nobody can be asked. See docs/specs/agent-consultation.md.
/// </summary>
internal sealed class AcpConsultClient : IAsyncDisposable {
	private readonly Lock _gate = new();
	private readonly StringBuilder _reply = new();
	private readonly List<string> _denied = [];
	private readonly Func<bool> _allows;

	private AcpConsultClient(AcpTransientConnection connection, Func<bool> allows) {
		Connection = connection;
		_allows = allows;
		connection.ListenReply(OnRequest, text => { lock (_gate) _reply.Append(text); },
			() => { lock (_gate) _reply.Clear(); });
	}

	private string Name => Connection.Definition.Name;

	/// <summary>The process's connection.</summary>
	public AcpTransientConnection Connection { get; }

	/// <summary>The reply so far, followed by the requests denied so far.</summary>
	public string Reply {
		get { lock (_gate) return AgentConsultSuccess.WithDenied(_reply.ToString().Trim(), _denied); }
	}

	/// <summary>
	/// Launches <paramref name="definition"/> in <paramref name="workspace"/>; throws when its command can't start. While
	/// <paramref name="allows"/> holds, a permission request gets the agent's allow option, as the user's setting says.
	/// </summary>
	public static AcpConsultClient Start(AcpAgentDefinition definition, string workspace, Func<bool> allows) =>
		new(AcpTransientConnection.Start(definition, workspace), allows);

	/// <summary>Forgets what was collected, such as the history a restored session replays.</summary>
	public void Reset() {
		lock (_gate) {
			_reply.Clear();
			_denied.Clear();
		}
	}

	public ValueTask DisposeAsync() => Connection.DisposeAsync();

	/// <summary>Opens one throwaway session and returns the controls it advertises, or throws why it couldn't.</summary>
	public static Task<IReadOnlyList<AgentControlAxis>> ProbeAsync(AcpAgentDefinition definition, CancellationToken ct) =>
		ProbeAsync(definition, (_, setup) => Task.FromResult(AcpConfigurationOptions.ReadIfPresent(setup)), ct);

	/// <summary>
	/// Opens one throwaway session and applies <paramref name="model"/> as a query would, so model-dependent options
	/// are current. A model the agent refuses leaves the defaults selected, for the caller to flag.
	/// </summary>
	public static Task<InferenceControls> ProbeInferenceAsync(AcpAgentDefinition definition, string model, CancellationToken ct) =>
		ProbeAsync(definition, async (client, setup) => {
			var defaults = AcpConfigurationOptions.ReadIfPresent(setup);
			var selected = defaults;
			if (model.Length > 0) {
				var profile = new InferenceProviderProfile { Model = model, Effort = "", FastMode = InferenceFastMode.Inherit };
				try {
					selected = await client.Connection.ApplyProfileAsync(profile, ct).ConfigureAwait(false);
				} catch (AcpInferenceProfileException) {
					// The refused model stays configured and selected; the pickers flag it as not offered.
				}
			}
			return new InferenceControls { Defaults = defaults, Selected = selected };
		}, ct);

	private static async Task<T> ProbeAsync<T>(
		AcpAgentDefinition definition,
		Func<AcpConsultClient, JsonElement, Task<T>> read,
		CancellationToken ct) {
		string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
		await using var connection = AcpTransientConnection.Start(definition, home);
		try {
			var client = new AcpConsultClient(connection, static () => false);
			return await read(client, await client.OpenSessionAsync(home, ct).ConfigureAwait(false)).ConfigureAwait(false);
		} catch (AcpAuthenticationRequiredException) {
			throw new InvalidOperationException(connection.AuthenticationRequired);
		} catch (Exception ex) when (ex is IOException or AcpProtocolException) {
			throw await connection.FailureAsync($"{definition.Name} didn't open a session", ex).ConfigureAwait(false);
		}
	}

	/// <summary>Runs one consult turn; every non-cancellation failure is returned as a value.</summary>
	public static async Task<AgentConsultOutcome> ConsultAsync(
		AcpAgentDefinition definition,
		AgentConsultRequest request,
		CancellationToken ct) {
		AcpTransientConnection connection;
		try {
			connection = AcpTransientConnection.Start(definition, request.Workspace);
		} catch (Exception ex) when (AcpTransientConnection.IsStartFailure(ex)) {
			return Failure(request.Model, [], $"{definition.Name} could not be started: {ex.Message}");
		}

		await using (connection) {
			return await new AcpConsultClient(connection, static () => false).RunAsync(request, ct).ConfigureAwait(false);
		}
	}

	private async Task<JsonElement> OpenSessionAsync(string workspace, CancellationToken ct) {
		await Connection.InitializeAsync(ct).ConfigureAwait(false);
		return await Connection.OpenSessionAsync(workspace, ct).ConfigureAwait(false);
	}

	private async Task<AgentConsultOutcome> RunAsync(AgentConsultRequest request, CancellationToken ct) {
		IReadOnlyList<AgentControlAxis> controls = [];
		try {
			var setup = await OpenSessionAsync(request.Workspace, ct).ConfigureAwait(false);
			controls = AcpConfigurationOptions.ReadIfPresent(setup);
			if (request.Model.Length > 0) {
				try {
					controls = await Connection.ApplyProfileAsync(new InferenceProviderProfile {
						Model = request.Model,
						Effort = string.Empty,
						FastMode = InferenceFastMode.Inherit,
					}, ct).ConfigureAwait(false);
				} catch (AcpInferenceProfileException ex) {
					return Failure(request.Model, controls, $"{ex.Message} {AdvertisedModels(controls)}");
				}
			}

			var (stopReason, _) = await Connection.PromptAsync(
				new JsonArray(AcpContent.Text(EmbeddedAgentGuidance.ConsultInstructions + "\n\n" + request.Prompt)), ct).ConfigureAwait(false);
			return Complete(stopReason, InferenceControlAxes.Model(controls)?.Value ?? request.Model, controls);
		} catch (OperationCanceledException) {
			throw;
		} catch (AcpAuthenticationRequiredException) {
			return Failure(request.Model, controls, Connection.AuthenticationRequired);
		} catch (Exception ex) when (ex is AcpProtocolException or IOException or InvalidOperationException) {
			return Failure(request.Model, controls, $"{Name} did not complete the consult: {ex.Message}");
		}
	}

	private AgentConsultOutcome Complete(string stopReason, string model, IReadOnlyList<AgentControlAxis> controls) {
		lock (_gate) {
			if (stopReason != "end_turn") return Failure(model, controls, $"{Name} stopped with '{stopReason}' before replying.");
			string reply = _reply.ToString().Trim();
			return reply.Length == 0
				? Failure(model, controls, $"{Name} returned no reply.")
				: new AgentConsultSuccess { ModelId = model, Controls = controls, Reply = reply, Denied = [.. _denied] };
		}
	}

	private void OnRequest(long id, string method, JsonElement parameters) {
		if (method != "session/request_permission" || parameters.ValueKind != JsonValueKind.Object) {
			_ = Connection.RefuseAsync(id, method);
			return;
		}

		string title = parameters.TryGetProperty("toolCall", out var tool) ? tool.GetStringOrEmpty("title") : string.Empty;
		// A mode change is the user's own choice even when everything else is allowed.
		if (_allows() && tool.GetStringOrNull("kind") != "switch_mode" && AcpPermissionOptions.Allow(parameters) is { } allowed) {
			_ = Connection.RespondAsync(id, allowed);
			return;
		}
		lock (_gate) _denied.Add(title.Length > 0 ? title : "an unnamed action");
		_ = Connection.RespondAsync(id, AcpPermissionOptions.Reject(parameters));
	}

	private static string AdvertisedModels(IReadOnlyList<AgentControlAxis> controls) =>
		InferenceControlAxes.Model(controls) is { } model
			? "Advertised models: " + string.Join(", ", model.Options.Select(option => $"{option.Id} ({option.Label})")) + "."
			: "It advertises no model selector.";

	private static AgentConsultFailure Failure(string model, IReadOnlyList<AgentControlAxis> controls, string detail) =>
		new() { ModelId = model, Controls = controls, Detail = detail };
}
