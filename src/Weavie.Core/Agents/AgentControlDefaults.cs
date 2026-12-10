using Weavie.Core.Sessions;
using Weavie.Core.Workflows;

namespace Weavie.Core.Agents;

/// <summary>
/// What a conversation of a provider starts on: the provider's saved defaults with the default role's model and options
/// over them. The one reader, so a new session, a consultation and a cross-provider stage agree.
/// </summary>
public sealed class AgentControlDefaults(AcpControlStore saved, WorkflowRoleStore roles) {
	/// <summary>The role new <paramref name="providerId"/> sessions start on, or <see langword="null"/> when none is set.</summary>
	public string? DefaultRole(string providerId) => roles.DefaultFor(providerId);

	/// <summary>The saved values of <paramref name="providerId"/> alone, by axis id.</summary>
	public IReadOnlyDictionary<string, string> Saved(string providerId) => saved.Resolve(providerId);

	/// <summary>What a <paramref name="providerId"/> conversation starts on under its default role.</summary>
	public AgentControlTargets Resolve(string providerId) => Resolve(providerId, DefaultRole(providerId));

	/// <summary>What a <paramref name="providerId"/> conversation starts on from <paramref name="seed"/>: a model over the saved defaults, else its role's.</summary>
	public AgentControlTargets Resolve(string providerId, AgentSeed seed) {
		ArgumentNullException.ThrowIfNull(seed);
		return seed.Model is { } model
			? new(new Dictionary<string, string>(saved.Resolve(providerId), StringComparer.Ordinal), model)
			: Resolve(providerId, seed.Role ?? DefaultRole(providerId));
	}

	/// <summary>What a <paramref name="providerId"/> conversation starts on under <paramref name="role"/>; a role that runs elsewhere adds nothing.</summary>
	public AgentControlTargets Resolve(string providerId, string? role) {
		var values = new Dictionary<string, string>(saved.Resolve(providerId), StringComparer.Ordinal);
		if (Role(providerId, role) is not { } agent) return new(values, null);
		foreach (var (axis, value) in agent.Options) values[axis] = value;
		return new(values, agent.Model);
	}

	/// <summary>What fills <paramref name="role"/> on <paramref name="providerId"/> itself, or <see langword="null"/>.</summary>
	public WorkflowRoleAgent? Role(string providerId, string? role) =>
		role is not null && roles.Find(providerId, role) is { } agent && agent.Provider == providerId ? agent : null;

	/// <summary>Saves <paramref name="values"/> as <paramref name="providerId"/>'s defaults and <paramref name="role"/> as the role its sessions start on.</summary>
	public void Set(string providerId, IReadOnlyDictionary<string, string> values, string role) {
		ArgumentNullException.ThrowIfNull(values);
		foreach (var (axis, value) in values) saved.Set(providerId, axis, value);
		roles.SetDefault(providerId, role);
	}
}
