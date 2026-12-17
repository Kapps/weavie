using Weavie.Core.Workflows;

namespace Weavie.Core.Agents;

/// <summary>One role as a session lists it.</summary>
/// <param name="Name">The role's name.</param>
/// <param name="Model">Its model in the agent's own words, e.g. "Opus 5.5".</param>
/// <param name="Summary">Its model and option values in the agent's own words, e.g. "Opus 5.5 · Xhigh".</param>
/// <param name="Unavailable">Why this session can't take it, or <see langword="null"/>.</param>
public sealed record AgentRoleEntry(string Name, string Model, string Summary, string? Unavailable);

/// <summary>The roles saved for one provider's sessions, described against what the agent advertises.</summary>
public static class AgentRoleCatalog {
	/// <summary>
	/// The roles of <paramref name="providerId"/> sessions; <paramref name="axes"/> label the values and is empty before a
	/// conversation advertised any, when ids stand in. <paramref name="providerName"/> names another provider for the reason.
	/// </summary>
	public static IReadOnlyList<AgentRoleEntry> For(
		string providerId, AgentRoleSnapshot roles, IReadOnlyList<AgentControlAxis> axes, Func<string, string> providerName) {
		ArgumentNullException.ThrowIfNull(roles);
		ArgumentNullException.ThrowIfNull(axes);
		ArgumentNullException.ThrowIfNull(providerName);
		var model = AgentControlRules.ModelAxis(axes);
		return [.. roles.Roles.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => {
			var (name, agent) = pair;
			if (agent.Provider != providerId) return new AgentRoleEntry(name, agent.Model, agent.Model, $"Runs on {providerName(agent.Provider)}");
			string? missing = model is not null && model.Options.All(option => option.Id != agent.Model) ? WorkflowAgentControls.Stale(agent.Model) : null;
			string label = model?.Options.FirstOrDefault(option => option.Id == agent.Model)?.Label ?? agent.Model;
			return new AgentRoleEntry(name, label, Summary(label, agent.Options, axes), missing);
		})];
	}

	// The model, then each option the role sets: a choice by its label, a switch by its name when on.
	internal static string Summary(string model, IReadOnlyDictionary<string, string> options, IReadOnlyList<AgentControlAxis> axes) {
		IEnumerable<string> parts = [
			model,
			.. axes.Where(axis => options.ContainsKey(axis.Id)).SelectMany<AgentControlAxis, string>(axis =>
				AgentControlRules.IsSwitch(axis) ? AgentControlRules.On(axis, options[axis.Id]) ? [axis.Label] : []
				: [axis.Options.FirstOrDefault(option => option.Id == options[axis.Id])?.Label ?? options[axis.Id]]),
		];
		return string.Join(" · ", parts);
	}
}
