using Weavie.Core.Sessions;
using Weavie.Core.Workflows;

namespace Weavie.Core.Agents;

/// <summary>A standalone model preset. The new-session picker can show its summary before the agent advertises any options.</summary>
public sealed record AgentModelSetup(string Model, IReadOnlyDictionary<string, string> Options, string Summary) {
	/// <summary>Compares native ids regardless of display labels or option order.</summary>
	public bool Matches(AgentModelSetup? other) => other is not null && Model == other.Model && Options.Count == other.Options.Count
		&& Options.All(pair => other.Options.GetValueOrDefault(pair.Key) == pair.Value);
}

/// <summary>A provider's independent model preset and permission choices.</summary>
public sealed record AgentStartSettings(AgentModelSetup? Setup, IReadOnlyDictionary<string, string> Permissions) {
	/// <summary>No overrides.</summary>
	public static AgentStartSettings Empty { get; } = new(null, new Dictionary<string, string>());
}

/// <summary>One committed view of a provider's presets and the default chosen for new sessions.</summary>
public sealed record AgentRoleSnapshot(long Revision, IReadOnlyDictionary<string, WorkflowRoleAgent> Roles, string? DefaultRole, AgentStartSettings Start) {
	/// <summary>The agent filling a role locally, if any.</summary>
	public WorkflowRoleAgent? Local(string provider, string? role) =>
		role is not null && Roles.TryGetValue(role, out var agent) && agent.Provider == provider ? agent : null;
}

/// <summary>Resolves a provider's defaults for new sessions, consultations and cross-provider stages.</summary>
public sealed class AgentControlDefaults(AcpControlStore saved, WorkflowRoleStore roles) {
	/// <summary>The role new sessions start on, or null for an independent model.</summary>
	public string? DefaultRole(string providerId) => roles.Snapshot(providerId).DefaultRole;

	/// <summary>The provider values underneath an explicit model or role.</summary>
	public IReadOnlyDictionary<string, string> Saved(string providerId) => Base(providerId, roles.Snapshot(providerId));

	private Dictionary<string, string> Base(string providerId, AgentRoleSnapshot snapshot) {
		var values = new Dictionary<string, string>(saved.Resolve(providerId), StringComparer.Ordinal);
		foreach (var (axis, value) in snapshot.Start.Permissions) values[axis] = value;
		return values;
	}

	/// <summary>What a conversation starts on when no model or role is requested.</summary>
	public AgentControlTargets Resolve(string providerId) => Seed(providerId, AgentSeed.Default).Targets;

	/// <summary>Resolves the role name and values together, once per session opening.</summary>
	internal (string? Role, AgentControlTargets Targets) Seed(string providerId, AgentSeed seed) {
		var snapshot = roles.Snapshot(providerId);
		var values = Base(providerId, snapshot);
		if (seed.Model is { } model) return (null, new(values, model));
		if (seed.Role is null && snapshot.Start.Setup is { } setup) {
			foreach (var (axis, value) in setup.Options) values[axis] = value;
			return (null, new(values, setup.Model));
		}
		string? role = seed.Role ?? snapshot.DefaultRole;
		if (snapshot.Local(providerId, role) is not { } agent) return (null, new(values, null));
		foreach (var (axis, value) in agent.Options) {
			if (seed.Role is not null || !snapshot.Start.Permissions.ContainsKey(axis)) values[axis] = value;
		}
		return (role, new(values, agent.Model));
	}

	/// <summary>What fills a role on the provider itself, or null.</summary>
	public WorkflowRoleAgent? Role(string providerId, string? role) => roles.Snapshot(providerId).Local(providerId, role);

	/// <summary>Compares the session with the latest saved definition, including options inherited from the provider.</summary>
	public AgentDefaultChoice Choice(string providerId, AgentRoleSnapshot snapshot, SessionAgentControlsRecord? session, IReadOnlyList<AgentControlAxis> axes, bool edited) {
		ArgumentNullException.ThrowIfNull(snapshot);
		ArgumentNullException.ThrowIfNull(axes);
		var defaults = Base(providerId, snapshot);
		var current = snapshot.Local(providerId, snapshot.DefaultRole);
		var candidate = snapshot.Local(providerId, session?.Role);
		var permissions = new Dictionary<string, string>(snapshot.Start.Permissions, StringComparer.Ordinal);
		string? Prior(string id) => permissions.GetValueOrDefault(id) ?? defaults.GetValueOrDefault(id) ?? session?.Opened.GetValueOrDefault(id);
		List<AgentPermissionChange> changes = [];
		foreach (var axis in axes.Where(AgentControlRules.Permission)) {
			// A linked role may itself supply access. Moving its star must preserve those effective defaults.
			if (current?.Options.TryGetValue(axis.Id, out string? access) == true && access != "plan") permissions.TryAdd(axis.Id, access);
			string? prior = Prior(axis.Id);
			if (axis.Value == "plan" || prior == axis.Value) continue;
			string from = axis.Options.FirstOrDefault(option => option.Id == prior)?.Label ?? prior ?? "Provider default";
			changes.Add(new(axis.Id, axis.Label, from, axis.ValueLabel, axis.Value));
		}

		var model = AgentControlRules.ModelAxis(axes);
		var options = axes.Where(axis => axis != model && AgentControlRules.ModelSetting(axis))
			.ToDictionary(axis => axis.Id, axis => axis.Value, StringComparer.Ordinal);
		var setup = model is null ? null : new AgentModelSetup(model.Value, options, AgentRoleCatalog.Summary(model.ValueLabel, options, axes));
		bool PreservesAccess(KeyValuePair<string, string> option) =>
			option.Value != "plan" && option.Value == Prior(option.Key)
			&& axes.Any(axis => axis.Id == option.Key && AgentControlRules.Permission(axis));

		bool matches = !edited && candidate is not null && candidate.Model == model?.Value
			&& candidate.Options.All(pair => options.GetValueOrDefault(pair.Key) == pair.Value || PreservesAccess(pair))
			&& options.All(pair => pair.Value == (candidate.Options.GetValueOrDefault(pair.Key) ?? Prior(pair.Key)));
		return new(matches ? session?.Role : null, setup, permissions, changes);
	}
}

/// <summary>One access change requiring explicit confirmation.</summary>
public sealed record AgentPermissionChange(string Axis, string Label, string From, string To, string Value);

/// <summary>The settings behind the session's two default actions.</summary>
public sealed record AgentDefaultChoice(string? Link, AgentModelSetup? Setup, IReadOnlyDictionary<string, string> Permissions, IReadOnlyList<AgentPermissionChange> Changes) {
	/// <summary>Save only the model, following the role when it is safe to do so.</summary>
	public AgentStartSettings ModelSettings() => new(Link is null ? Setup : null, Permissions);

	/// <summary>Save only the reviewed permission changes.</summary>
	public AgentStartSettings PermissionSettings(AgentModelSetup? existing) {
		var values = new Dictionary<string, string>(Permissions, StringComparer.Ordinal);
		foreach (var change in Changes) values[change.Axis] = change.Value;
		return new(existing, values);
	}
}
