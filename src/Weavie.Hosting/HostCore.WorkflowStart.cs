using Weavie.Core.Agents;
using Weavie.Core.Configuration;
using Weavie.Core.FileSystem;
using Weavie.Core.Inference;
using Weavie.Core.Workflows;
using Weavie.Workflows;

namespace Weavie.Hosting;

// Starting a workflow from the new-session composer: the workflows it offers in the chosen provider's sessions, the
// roles they still need a model for, and the suggestions, all read from the same catalog a start resolves. See
// docs/specs/new-session-workflow-picker/design.md and docs/specs/workflow-roles/design.md.
public sealed partial class HostCore {
	private const string SourceGoneMessage = "The source session no longer exists.";

	// Where a start reads its workflows and conventions from: the session it is made from when that is in the
	// start's repo, else the repo itself. It is read before any worktree exists, so a bad start leaves no session
	// behind and the new one runs what was checked.
	private static string LaunchRoot(SessionSlot? source, string repoRoot) =>
		source is not null && PathIdentity.Equals(source.Repo.Root, repoRoot) ? source.WorktreePath : repoRoot;

	// The repo a start is made in and the folder it reads from.
	private readonly record struct Launch(string RepoRoot, string Root);

	// A start names its repo by path, else it is its source session's, else the home folder's.
	private async Task<Launch> LaunchAsync(string? sourceId, string? repo, CancellationToken ct) {
		var source = string.IsNullOrWhiteSpace(sourceId)
			? null
			: _sessions?.Find(sourceId) ?? throw new InvalidOperationException(SourceGoneMessage);
		string repoRoot = (source?.Repo ?? Home).Root;
		if (!string.IsNullOrWhiteSpace(repo)) {
			repoRoot = await RepoRootAsync(RepoPath(repo, source), ct).ConfigureAwait(false);
			// Its settings overlay is read before the repo has a session here.
			_settings.RegisterWorkspace(repoRoot);
		}

		return new(repoRoot, LaunchRoot(source, repoRoot));
	}

	// The one rule for a workflow's roles in sessions of the provider described by info.
	private WorkflowRoleResolver RoleResolver(AgentProviderInfo info) => new(_workflowRoles, info, _agentConsultation);

	private AgentProviderInfo RequireProvider(string providerId) => WeavieWorkflows.RequireProvider(_agentProviders, providerId);

	private Task<WorkflowStartOptions> WorkflowStartOptionsAsync(Launch launch, string providerId, CancellationToken ct) {
		string configured = _settings.RequireString(WorkflowSettings.Default, launch.RepoRoot);
		var roles = RoleResolver(RequireProvider(providerId));
		return Task.Run(() => WorkflowStartOptions.From(WeavieWorkflows.Catalog(launch.Root), configured, roles), ct);
	}

	// Every role a workflow asks for as the composer shows it: what fills it, why that can't be used, and whether an
	// agent of another provider could fill it.
	private static IReadOnlyList<WorkflowRoleWire> RoleWires(WorkflowStartOption option, WorkflowRoleResolver resolver, IReadOnlyList<AgentRosterEntry> roster, string? elsewhere) {
		var definition = option.Entry.Definition!;
		return [.. definition.Roles.Select(role => {
			var gap = option.Roles!.Unfilled.FirstOrDefault(candidate => candidate.Role == role);
			var agent = gap is null ? option.Roles.Agents.First(filled => filled.Name == role) : gap.Saved?.For(role);
			return new WorkflowRoleWire(
				role,
				agent is null ? null : new RoleAgentWire(agent.Provider, agent.Model!, agent.Options, Summary(agent, roster)),
				gap?.Problem,
				elsewhere is null ? null : resolver.Immovable(definition, role, elsewhere));
		})];
	}

	// A filled role in one line: its model, where it runs when that isn't the session's provider, and its options.
	private static string Summary(WorkflowAgent agent, IReadOnlyList<AgentRosterEntry> roster) {
		// A provider removed since the role was saved has only its id left to show.
		var entry = roster.FirstOrDefault(candidate => candidate.Provider.Id == agent.Provider);
		string model = entry?.Models?.Models.FirstOrDefault(option => option.Id == agent.Model)?.Label ?? agent.Model!;
		return string.Join(" · ", [
			model, .. entry == roster[0] ? Array.Empty<string>() : [entry?.Provider.Name ?? agent.Provider],
			.. agent.Options.Select(option => $"{option.Key} {option.Value}"),
		]);
	}

	private async Task<WorkflowStartCatalog> WorkflowStartCatalogAsync(WorkflowStartTarget target, CancellationToken ct) {
		var launch = await LaunchAsync(target.SourceId, target.Repo, ct).ConfigureAwait(false);
		var options = await WorkflowStartOptionsAsync(launch, target.ProviderId, ct).ConfigureAwait(false);
		var resolver = RoleResolver(RequireProvider(target.ProviderId));
		// The session's provider first, then every other.
		IReadOnlyList<AgentRosterEntry> roster = [.. _agentConsultation.Roster().OrderBy(entry => entry.Provider.Id != target.ProviderId)];
		IReadOnlyList<RoleProviderWire> providers = [.. roster
			.Where(entry => entry == roster[0] || entry.Unconsultable is null)
			.Select(entry => new RoleProviderWire(entry.Provider.Id, entry.Provider.Name))];
		string? elsewhere = providers.Skip(1).FirstOrDefault()?.Id;
		return new(
			[.. options.Offered.Select(option => new WorkflowOptionWire(
				option.Entry.Id,
				option.Entry.Definition?.Description ?? "",
				option.Problem,
				option.Problem is null ? RoleWires(option, resolver, roster, elsewhere) : []))],
			providers,
			options.Default,
			options.DefaultProblem,
			AutomaticInferenceEnabled());
	}

	private async Task<WorkflowSuggestionResult> SuggestWorkflowAsync(WorkflowSuggestionRequest request, CancellationToken ct) {
		if (!request.UserInitiated && !AutomaticInferenceEnabled()) return new(false, null, null);
		var launch = await LaunchAsync(request.SourceId, request.Repo, ct).ConfigureAwait(false);
		string root = launch.Root;
		var options = await WorkflowStartOptionsAsync(launch, request.ProviderId, ct).ConfigureAwait(false);
		var suggestion = await new WorkflowSuggester(_decisions, _decisionHistory, Log)
			.SuggestAsync(options.Startable, request.Prompt, root, _settings.RequireNumber(WorkflowSettings.SuggestionConfidence),
				request.UserInitiated ? InferenceInvocationOrigin.UserInitiated : InferenceInvocationOrigin.Automatic, ct)
			.ConfigureAwait(false);
		return Reply(suggestion, static (applies, workflow, error) => new WorkflowSuggestionResult(applies, workflow, error));
	}

	// The composer's reply to a suggestion: whether it applies, its choice, and why it failed.
	private static T Reply<T>(WorkflowSuggestion suggestion, Func<bool, string?, string?, T> reply) => suggestion switch {
		WorkflowSuggestion.Chosen chosen => reply(true, chosen.Choice, null),
		WorkflowSuggestion.Failed failed => reply(false, null, failed.Reason),
		_ => reply(false, null, null),
	};

	// A role's pickers for one provider: its models, answered once they aren't being probed, then what the chosen
	// model offers, asked of the agent.
	private async Task<WorkflowRoleControls> RoleControlsAsync(RoleControlsRequest request, CancellationToken ct) {
		var info = RequireProvider(request.ProviderId);
		var entry = await _agentModels.SettledAsync(info.Id, ct).ConfigureAwait(false);
		return entry is { Status: AgentModelStatus.Ready, Models: var models }
			? await WorkflowRoleAxes.AskAsync(
				info, _agentProviders.Providers.FirstOrDefault(p => p.Info.Id == info.Id) as IInferenceProvider, models, request.Model, ct)
				.ConfigureAwait(false)
			: new([], entry?.Error ?? $"{info.Name} offers no model to choose.");
	}

	// What a new session of one provider can start on: its roles, labelled by the provider's models once those are
	// listed, and the models themselves, with the one a start on neither runs.
	private async Task<SessionRolesReply> SessionRolesAsync(SessionRolesRequest request, CancellationToken ct) {
		var info = RequireProvider(request.ProviderId);
		// A terminal agent chooses its model in its own terminal, so a role can't apply to it.
		if (!info.Capabilities.HasFlag(AgentProviderCapabilities.StructuredPane)) return new([], null, [], null, null, null);
		var entry = await _agentModels.ProbedAsync(info.Id, ct).ConfigureAwait(false);
		var models = entry is { Status: AgentModelStatus.Ready } ? entry.Models : [];
		IReadOnlyList<AgentControlAxis> axes = models.Count > 0
			? [new AgentControlAxis { Id = "model", Label = "Model", Category = "model", Kind = "select", Value = "", ValueLabel = "", Options = models }]
			: [];
		var snapshot = _workflowRoles.Snapshot(info.Id);
		string? role = snapshot.DefaultRole;
		string? opening = entry?.ModelAxisId is { } axis && _agentDefaults.Saved(info.Id).TryGetValue(axis, out string? saved) ? saved : entry?.Opening;
		return new(
			AgentRoleCatalog.For(info.Id, snapshot, axes, id => _agentProviders.FindInfo(id)?.Name ?? id),
			snapshot.Local(info.Id, role) is null ? null : role,
			models,
			opening,
			snapshot.Start.Setup?.Summary,
			entry is { Status: AgentModelStatus.Failed } ? $"Couldn't list {info.Name}'s models: {entry.Error}" : null);
	}

	private async Task<RoleSuggestionResult> SuggestRoleAsync(RoleSuggestionRequest request, CancellationToken ct) {
		string root = (await LaunchAsync(request.SourceId, request.Repo, ct).ConfigureAwait(false)).Root;
		var resolver = RoleResolver(RequireProvider(request.ProviderId));
		var definition = await Task.Run(() => WeavieWorkflows.Catalog(root).Winner(request.Workflow)?.Definition, ct).ConfigureAwait(false);
		var read = definition is null ? null : resolver.Read(definition);
		// Only a role with nothing saved is suggested; a saved model that has gone is the user's to replace.
		if (read is not { Refusal: null } || read.Unfilled.FirstOrDefault(gap => gap.Role == request.Role) is not { Saved: null }) {
			return new(false, null, null);
		}
		var suggestion = await new WorkflowSuggester(_decisions, _decisionHistory, Log).SuggestRoleAsync(
			definition!, request.Role, read.Offered, root, _settings.RequireNumber(WorkflowSettings.DecisionConfidence), ct)
			.ConfigureAwait(false);
		return Reply(suggestion, static (applies, model, error) => new RoleSuggestionResult(applies, model, error));
	}

	internal sealed record WorkflowStartTarget(string? SourceId, string? Repo, string ProviderId);

	internal sealed record WorkflowSuggestionRequest(string? SourceId, string? Repo, string ProviderId, string Prompt, bool UserInitiated);

	/// <summary>What fills a role: the agent's ids and the one line that names it.</summary>
	internal sealed record RoleAgentWire(string Provider, string Model, IReadOnlyDictionary<string, string> Options, string Summary);

	/// <summary>
	/// A role a workflow asks for: its saved agent (null for none), why that can't be used (null when it can, or none
	/// is saved), and why no other provider's agent can fill it (null when one can).
	/// </summary>
	internal sealed record WorkflowRoleWire(string Role, RoleAgentWire? Agent, string? Problem, string? Immovable);

	internal sealed record RoleProviderWire(string Id, string Name);

	internal sealed record WorkflowOptionWire(string Id, string Description, string? Error, IReadOnlyList<WorkflowRoleWire> Roles);

	/// <summary><c>Providers</c> are those a role's agent can be on: the session's first.</summary>
	internal sealed record WorkflowStartCatalog(
		IReadOnlyList<WorkflowOptionWire> Workflows, IReadOnlyList<RoleProviderWire> Providers, string? Default, string? DefaultProblem, bool AutomaticSuggestions);

	internal sealed record WorkflowSuggestionResult(bool Applies, string? Workflow, string? Error);

	internal sealed record RoleControlsRequest(string ProviderId, string Model);

	internal sealed record SessionRolesRequest(string ProviderId);

	/// <summary>
	/// A provider's roles and which of them new sessions start on, its models, the id of the model a start on no role
	/// runs (null when the agent never said), and why its models couldn't be listed.
	/// </summary>
	internal sealed record SessionRolesReply(
		IReadOnlyList<AgentRoleEntry> Roles, string? Default, IReadOnlyList<AgentControlOption> Models, string? Opening, string? Setup, string? Error);

	internal sealed record RoleSuggestionRequest(string? SourceId, string? Repo, string ProviderId, string Workflow, string Role);

	internal sealed record RoleSuggestionResult(bool Applies, string? Model, string? Error);
}
