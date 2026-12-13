using Weavie.Core.Agents;
using Weavie.Core.Connectors;
using Weavie.Core.Inference;
using Weavie.Core.Sessions;

namespace Weavie.AgentClientProtocol;

/// <summary>Creates native structured sessions for one installed ACP agent.</summary>
public sealed class AcpAgentProvider : IAgentProvider, IAgentInferenceProvider, IAgentConsultProvider, IConnectorHelperProvider {
	private readonly Func<AcpAgentDefinition> _currentDefinition;
	private readonly AcpSessionStore _sessions;
	private readonly AgentControlDefaults _defaults;
	private readonly Action<string> _log;

	/// <summary>Creates a provider for one fixed <paramref name="definition"/>.</summary>
	public AcpAgentProvider(
		AcpAgentDefinition definition,
		AcpSessionStore sessions,
		AgentControlDefaults defaults,
		Action<string> log) : this(definition, () => definition, sessions, defaults, log) { }

	/// <summary>Creates a provider whose new processes resolve through <paramref name="currentDefinition"/>.</summary>
	public AcpAgentProvider(
		AcpAgentDefinition definition,
		Func<AcpAgentDefinition> currentDefinition,
		AcpSessionStore sessions,
		AgentControlDefaults defaults,
		Action<string> log) {
		ArgumentNullException.ThrowIfNull(definition);
		ArgumentNullException.ThrowIfNull(currentDefinition);
		ArgumentNullException.ThrowIfNull(sessions);
		ArgumentNullException.ThrowIfNull(defaults);
		ArgumentNullException.ThrowIfNull(log);
		_currentDefinition = currentDefinition;
		_sessions = sessions;
		_defaults = defaults;
		_log = log;
		Info = new AgentProviderInfo {
			Id = definition.Id,
			Name = definition.Name,
			Capabilities = AgentProviderCapabilities.StructuredPane
				| AgentProviderCapabilities.CapabilityRegistry
				| AgentProviderCapabilities.Ide
				| AgentProviderCapabilities.Events
				| AgentProviderCapabilities.EditDisposition,
			Available = true,
			UnavailableReason = null,
		};
		InferenceInfo = new() {
			Categories = [InferenceModelCategory.Utility, InferenceModelCategory.Reasoning, InferenceModelCategory.Session],
			UtilityModel = $"{definition.Name}'s default model",
			UtilityEffort = "",
		};
	}

	/// <inheritdoc/>
	public AgentProviderInfo Info { get; }

	/// <inheritdoc/>
	public string? ConversationId(string workspace) => _sessions.Resolve(Info.Id, workspace);

	/// <inheritdoc/>
	public void SetConversation(string workspace, string? conversationId) => _sessions.Replace(Info.Id, workspace, conversationId is null ? [] : [new AcpConversationState {
		ConversationId = "", SessionId = conversationId, AnchorTurnNumber = 0, InitialPrompt = "", TurnNumber = 0, GuidanceSent = true, PlanTurns = new Dictionary<string, string>(), Failed = false,
	}], []);

	/// <inheritdoc/>
	public IReadOnlyList<AgentTranscriptEntry> ReadTranscript(string workspace) {
		IReadOnlyList<AgentPaneMessage> rows = [.. _sessions.ReadMessages(Info.Id, workspace).Where(message => message.ConversationId is null)];
		return AgentTranscript.FromPaneJournal(rows, _sessions.ReadBlocks(Info.Id, workspace, rows));
	}

	/// <inheritdoc/>
	public IAgentSession CreateSession(AgentSessionContext context) =>
		new AcpAgentSession(context, _currentDefinition, _sessions, _log);

	/// <inheritdoc/>
	/// <remarks>
	/// Explicit inference profile values select exact provider-advertised controls. Blank values retain the agent's
	/// defaults because ACP does not assign portable cost or capability semantics to provider-native values.
	/// </remarks>
	public InferenceProviderInfo InferenceInfo { get; }

	/// <inheritdoc/>
	public Task<InferenceControls> ProbeInferenceControlsAsync(string model, CancellationToken ct) =>
		AcpConsultClient.ProbeInferenceAsync(_currentDefinition(), model, ct);

	/// <inheritdoc/>
	public Task<InferenceProviderResult> QueryInferenceAsync(
		InferenceProviderRequest request,
		CancellationToken ct) {
		ArgumentNullException.ThrowIfNull(request);
		return AcpInferenceClient.QueryAsync(_currentDefinition(), request, ct);
	}

	/// <inheritdoc/>
	public Task<IReadOnlyList<AgentControlAxis>> ProbeControlsAsync(CancellationToken ct) =>
		AcpConsultClient.ProbeAsync(_currentDefinition(), ct);

	/// <inheritdoc/>
	public Task<AgentConsultOutcome> ConsultAsync(AgentConsultRequest request, CancellationToken ct) {
		ArgumentNullException.ThrowIfNull(request);
		return AcpConsultClient.ConsultAsync(_currentDefinition(), request, ct);
	}

	/// <inheritdoc/>
	public Task<IHeadlessAgentConversation> OpenHeadlessAsync(AgentHeadlessOpening opening, CancellationToken ct) {
		ArgumentNullException.ThrowIfNull(opening);
		return AcpHeadlessConversation.OpenAsync(_currentDefinition, _defaults, opening, ct);
	}

	/// <inheritdoc/>
	public IConnectorHelper OpenConnectorHelper(InferenceProviderProfile profile, string folder, TimeProvider time) {
		ArgumentNullException.ThrowIfNull(profile);
		ArgumentException.ThrowIfNullOrEmpty(folder);
		ArgumentNullException.ThrowIfNull(time);
		return new AcpConnectorHelper(_currentDefinition(), profile, folder, time, _log);
	}
}
