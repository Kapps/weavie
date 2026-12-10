namespace Weavie.Core.Agents;

/// <summary>One registered provider as another agent sees it when choosing whom to consult.</summary>
public sealed record AgentRosterEntry {
	/// <summary>The provider identity.</summary>
	public required AgentProviderInfo Provider { get; init; }

	/// <summary>Why the provider can't be consulted, or <c>null</c> when it can.</summary>
	public required string? Unconsultable { get; init; }

	/// <summary>The provider's latest model snapshot, when it is consultable.</summary>
	public required AgentModelEntry? Models { get; init; }
}

/// <summary>Resolves consult requests against the live provider catalog and records what each consult observed.</summary>
public sealed class AgentConsultation {
	private readonly AgentProviderRegistry _providers;
	private readonly AgentModelCatalog _models;

	/// <summary>Creates the service over the shared provider and model catalogs.</summary>
	public AgentConsultation(AgentProviderRegistry providers, AgentModelCatalog models) {
		ArgumentNullException.ThrowIfNull(providers);
		ArgumentNullException.ThrowIfNull(models);
		_providers = providers;
		_models = models;
	}

	/// <summary>A service with no providers, for MCP servers that never advertise the consult tools.</summary>
	public static AgentConsultation None { get; } = new(new AgentProviderRegistry(), new AgentModelCatalog(new AgentProviderRegistry()));

	/// <summary>Every registered provider, in registry order.</summary>
	public IReadOnlyList<AgentRosterEntry> Roster() => [.. _providers.Providers.Select(provider => new AgentRosterEntry {
		Provider = provider.Info,
		Unconsultable = Unconsultable(provider),
		Models = _models.Find(provider.Info.Id),
	})];

	/// <summary>Consults <paramref name="providerId"/>; every non-cancellation failure is returned as a value.</summary>
	public async Task<AgentConsultOutcome> ConsultAsync(
		string providerId,
		AgentConsultRequest request,
		CancellationToken ct) {
		ArgumentNullException.ThrowIfNull(request);
		if (Unconsultable(providerId) is { } refusal) {
			return new AgentConsultFailure { ModelId = request.Model, Controls = [], Detail = refusal };
		}

		var consultable = (IAgentConsultProvider)Find(providerId)!;

		var outcome = await consultable.ConsultAsync(request, ct).ConfigureAwait(false);
		if (outcome.Controls.Count > 0) _models.Observe(providerId, outcome.Controls, AgentModelSource.Consult);
		return outcome;
	}

	/// <summary>Opens a headless conversation on <paramref name="providerId"/>; throws with the reason it can't.</summary>
	public async Task<IHeadlessAgentConversation> OpenHeadlessAsync(string providerId, AgentHeadlessOpening opening, CancellationToken ct) {
		ArgumentNullException.ThrowIfNull(opening);
		if (Unconsultable(providerId) is { } refusal) throw new InvalidOperationException(refusal);
		var conversation = await ((IAgentConsultProvider)Find(providerId)!).OpenHeadlessAsync(opening, ct).ConfigureAwait(false);
		_models.Observe(providerId, conversation.ControlState.Axes, AgentModelSource.Consult);
		return conversation;
	}

	/// <summary>Why <paramref name="providerId"/> can't be consulted, or <see langword="null"/> when it can.</summary>
	public string? Unconsultable(string providerId) => Find(providerId) is { } provider
		? Unconsultable(provider)
		: $"No agent provider '{providerId}' is registered. Call listAgents for the exact provider id.";

	/// <summary><paramref name="providerId"/>'s latest model snapshot, or <see langword="null"/> when none was taken.</summary>
	public AgentModelEntry? Models(string providerId) => _models.Find(providerId);

	private IAgentProvider? Find(string providerId) => _providers.Providers.FirstOrDefault(candidate => candidate.Info.Id == providerId);

	private static string? Unconsultable(IAgentProvider provider) =>
		!provider.Info.Available
			? provider.Info.UnavailableReason ?? $"{provider.Info.Name} is not available."
			: provider is IAgentConsultProvider
				? null
				: $"{provider.Info.Name} can't be consulted; install its ACP agent from Manage ACP Agents instead.";
}
