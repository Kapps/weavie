using Weavie.Core.Agents;
using Weavie.Core.Commands;
using Weavie.Workflows;

namespace Weavie.Core.Workflows;

/// <summary>
/// Checks a workflow's agents against what the session's provider advertises and words every refusal; the model is
/// the axis in the <c>model</c> category, and the permission and plan controls are never the workflow's to change.
/// </summary>
public static class WorkflowAgentControls {
	private const string ModelCategory = "model";

	/// <summary>
	/// Why a session of <paramref name="provider"/> can't run <paramref name="definition"/> or a workflow its continuations lead to, with their roles filled by
	/// <paramref name="roles"/>, or <see langword="null"/>; a role <paramref name="roles"/> doesn't fill is the resolver's
	/// to word. With <paramref name="axes"/> (null while the controls aren't ready) it also checks the model, and the
	/// options whose model is the current one; the rest are checked when their stage opens. A stage whose agent is on
	/// another provider runs headless there, so it is checked against <paramref name="agents"/> and never this session.
	/// </summary>
	public static string? Refusal(
		WorkflowDefinition definition, IReadOnlyList<WorkflowAgent> roles, AgentProviderInfo provider, IReadOnlyList<AgentControlAxis>? axes,
		AgentConsultation agents) {
		ArgumentNullException.ThrowIfNull(definition);
		ArgumentNullException.ThrowIfNull(provider);
		ArgumentNullException.ThrowIfNull(agents);
		bool structured = provider.Capabilities.HasFlag(AgentProviderCapabilities.StructuredPane);
		foreach (var (stage, owner) in definition.Chain.SelectMany(owner => owner.All.Select(stage => (stage, owner)))) {
			string named = Named(definition, owner, stage.Id);
			if (ForksElsewhere(owner, stage, named, roles, provider) is { } forked) return forked;
			if (stage.Context != WorkflowContext.Continue && !structured) {
				return $"{named} requires its own conversation; {provider.Name} runs in a terminal.";
			}
			if (Asks(stage) is not { } asks) continue;
			if (!structured) {
				return $"{named} runs on {asks}, but {provider.Name} runs in a terminal, where a stage can't "
					+ "choose its model; run the workflow in a native agent session.";
			}
			if (owner.AgentOf(stage, roles) is not { } agent) continue;
			string? problem = agent.Provider != provider.Id ? Elsewhere(owner, stage, named, agent, provider, agents)
				: axes is null ? null
				: ModelProblem(named, agent, axes)
					?? OptionsProblem(named, agent, axes, agent.Model is null || agent.Model == ModelAxis(axes)?.Value);
			if (problem is not null) return problem;
		}

		return null;
	}

	// Only a conversation that starts from nothing can live on another provider: it opens there with no card, and continues there.
	private static string? Elsewhere(WorkflowDefinition definition, WorkflowStage stage, string named, WorkflowAgent agent, AgentProviderInfo provider, AgentConsultation agents) {
		string asks = Asks(definition.Opener(stage) ?? stage)!;
		return (definition.Opener(stage) ?? stage).Context != WorkflowContext.Fresh
				? $"{named} runs on {asks} of provider {agent.Provider}, but this session runs {provider.Id}; only a stage "
					+ "with context fresh can run on another provider."
			: stage.Run?.Skill is { } skill
				? $"{named} runs skill \"{skill}\" on {asks} of provider {agent.Provider}, where Weavie can't check that the agent "
					+ "offers it; give the stage a prompt."
			: agents.Unconsultable(agent.Provider) is { } unavailable ? $"{named} runs on {asks} of provider {agent.Provider}: {unavailable}"
			: agent.Model is { } model && agents.Models(agent.Provider) is { Status: AgentModelStatus.Ready } offered && offered.Models.All(o => o.Id != model)
				? $"{named} asks for model \"{model}\"; {agent.Provider} advertises {Ids(offered.Models.Select(o => o.Id))}."
			: null;
	}

	private static string? ForksElsewhere(WorkflowDefinition definition, WorkflowStage stage, string named, IReadOnlyList<WorkflowAgent> roles, AgentProviderInfo provider) =>
		stage is { Context: WorkflowContext.Fork, Reuse: null } && definition.Parent(stage) is { } parent
			&& definition.AgentOf(parent, roles) is { } source && source.Provider != provider.Id
				? $"{named} forks the conversation of stage \"{(definition.Opener(parent) ?? parent).Id}\", which runs on provider "
					+ $"{source.Provider}; a conversation there can't be forked."
				: null;

	/// <summary>Why a role <paramref name="provider"/> can't fill names the first stage that asks for it.</summary>
	public static string NoModelChoice(WorkflowDefinition definition, string role, AgentProviderInfo provider) {
		ArgumentNullException.ThrowIfNull(definition);
		ArgumentNullException.ThrowIfNull(provider);
		var (stage, owner) = definition.Chain.SelectMany(owner => owner.All.Select(stage => (stage, owner))).First(pair => pair.stage.Role == role);
		return $"{Named(definition, owner, stage.Id)} runs on role \"{role}\", but {provider.Name} offers no model to choose.";
	}

	/// <summary>
	/// Why <paramref name="definition"/> can't start: each of its <paramref name="gaps"/> in a session of
	/// <paramref name="provider"/>, and what the agent reading it does next: ask the user, never choose for them.
	/// </summary>
	public static string Unfilled(
		WorkflowDefinition definition, IReadOnlyList<WorkflowRoleGap> gaps, AgentProviderInfo provider, IReadOnlyList<AgentControlOption>? offered) {
		ArgumentNullException.ThrowIfNull(definition);
		ArgumentNullException.ThrowIfNull(gaps);
		ArgumentNullException.ThrowIfNull(provider);
		var each = gaps.Select(gap => gap.Problem is { } problem
			? $"role \"{gap.Role}\": {problem.TrimEnd('.')}"
			: $"role \"{gap.Role}\" has no agent for {provider.Id} sessions");
		string offers = offered is null ? "" : $" {provider.Name} offers {Ids(offered.Select(o => o.Id))}.";
		return $"Workflow {definition.Id} can't start: {string.Join("; ", each)}. Ask the user which model and options each of these "
			+ $"roles should use; never choose for them.{offers} Then save each with {CoreCommands.WorkflowSetRole} (role, provider "
			+ $"\"{provider.Id}\", agent) and start the workflow again.";
	}

	/// <summary>Why a role's saved model can't be used once its provider stops offering it.</summary>
	public static string Stale(string missingModel) => $"The saved model \"{missingModel}\" is no longer offered.";

	// A stage for refusals, with its workflow when it belongs to one the run continues in; stage ids are unique per file only.
	private static string Named(WorkflowDefinition definition, WorkflowDefinition owner, string stage) =>
		owner == definition ? $"Stage \"{stage}\"" : $"Stage \"{stage}\" of workflow {owner.Id}";

	// What a stage asks to run on, for refusals: its pinned agent or its role.
	private static string? Asks(WorkflowStage stage) =>
		stage.Agent is { } agent ? $"agent \"{agent}\"" : stage.Role is { } role ? $"role \"{role}\"" : null;

	/// <summary>The model <paramref name="agent"/> sets for stage <paramref name="stage"/>, or <see langword="null"/> when it names none.</summary>
	public static AgentControlValue? Model(string stage, WorkflowAgent agent, IReadOnlyList<AgentControlAxis> axes) {
		ArgumentNullException.ThrowIfNull(agent);
		if (ModelProblem($"Stage \"{stage}\"", agent, axes) is { } problem) throw new AgentControlException(problem);
		return agent.Model is null ? null : new AgentControlValue(ModelAxis(axes)!.Id, agent.Model);
	}

	/// <summary>Throws <see cref="AgentControlException"/> when <paramref name="axes"/> don't offer an option <paramref name="agent"/> sets.</summary>
	public static void CheckOptions(string stage, WorkflowAgent agent, IReadOnlyList<AgentControlAxis> axes) {
		ArgumentNullException.ThrowIfNull(agent);
		if (OptionsProblem($"Stage \"{stage}\"", agent, axes, true) is { } problem) {
			throw new AgentControlException(problem);
		}
	}

	/// <summary>The model axis, or <see langword="null"/> when the agent advertises none.</summary>
	public static AgentControlAxis? ModelAxis(IReadOnlyList<AgentControlAxis> axes) => AgentControlRules.ModelAxis(axes);

	/// <summary>Whether a run may change <paramref name="axis"/>.</summary>
	public static bool Changeable(AgentControlAxis axis) => AgentControlRules.RoleSettable(axis);

	/// <summary>The transcript line for <paramref name="subject"/>: the model, then each other axis <paramref name="held"/> names.</summary>
	public static string Line(string subject, IReadOnlyList<AgentControlAxis> axes, IReadOnlyCollection<string> held) {
		var model = ModelAxis(axes);
		IEnumerable<string> parts = [
			.. model is null ? [] : new[] { model.ValueLabel },
			.. axes.Where(a => a != model && held.Contains(a.Id)).Select(a => $"{a.Label} {a.ValueLabel}"),
		];
		return $"Workflow: {subject} on {string.Join(", ", parts)}";
	}

	private static string? ModelProblem(string named, WorkflowAgent agent, IReadOnlyList<AgentControlAxis> axes) =>
		agent.Model is not { } model ? null
		: ModelAxis(axes) is not { } axis ? $"{named} asks for model \"{model}\", but the agent advertises no model option."
		: axis.Options.Any(o => o.Id == model) ? null
		: $"{named} asks for model \"{model}\"; the agent advertises {Ids(axis.Options.Select(o => o.Id))}.";

	private static string? OptionsProblem(string named, WorkflowAgent agent, IReadOnlyList<AgentControlAxis> axes, bool current) =>
		agent.Options.Select(o => OptionProblem(named, o.Key, o.Value, axes, current)).FirstOrDefault(p => p is not null);

	// Without the stage's model in effect only the categories are known, so an unknown option or value can't be judged yet.
	private static string? OptionProblem(string named, string id, string value, IReadOnlyList<AgentControlAxis> axes, bool current) =>
		axes.FirstOrDefault(a => a.Id == id) switch {
			{ Category: ModelCategory } => $"{named} sets option \"{id}\", the model; name it as the agent's model instead.",
			{ } fixedAxis when !Changeable(fixedAxis) => $"{named} sets option \"{id}\", a permission mode; a workflow can't change what the "
				+ "agent may do without asking.",
			_ when !current => null,
			null => $"{named} sets option \"{id}\", which the agent doesn't advertise; it advertises "
				+ $"{Ids(axes.Where(Changeable).Where(a => a.Category != ModelCategory).Select(a => a.Id))}.",
			var axis when axis.Options.All(o => o.Id != value) =>
				$"{named} sets option \"{id}\" to \"{value}\"; the agent advertises {Ids(axis.Options.Select(o => o.Id))} for it.",
			_ => null,
		};

	private static string Ids(IEnumerable<string> ids) => string.Join(", ", ids) is { Length: > 0 } list ? list : "none";
}
