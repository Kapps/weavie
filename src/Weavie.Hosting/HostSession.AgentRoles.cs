using Weavie.Core.Agents;
using Weavie.Core.Configuration;
using Weavie.Core.Sessions;
using Weavie.Core.Workflows;
using Weavie.Hosting.Agents;
using Weavie.Workflows;

namespace Weavie.Hosting;

// The session's role: what its controls are measured against, and the four actions that change it. A role's values
// reach the agent like a workflow stage's, unsaved, and the session records them once the agent confirms.
public sealed partial class HostSession {
	/// <summary>The control values this session owns.</summary>
	internal SessionAgentControls AgentControls { get; }
	private readonly AgentControlDefaults _agentDefaults;
	private readonly WorkflowRoleStore _roles;
	private readonly AgentProviderRegistry _agentProviders;
	private readonly string _agentProviderId;
	private IDisposable? _defaultRoleWatch;

	private void WireAgentRoles() {
		Agent.Roles = RoleState;
		Agent.PushControls = ReplayRoles;
		AgentControls.Changed += ReplayRoles;
		Workflow.Changed += ReplayRoles;
		_roles.Changed += ReplayRoles;
		_defaultRoleWatch = _settings.Subscribe(AgentSettings.DefaultRole, _ => ReplayRoles());
	}

	private void UnwireAgentRoles() {
		AgentControls.Changed -= ReplayRoles;
		Workflow.Changed -= ReplayRoles;
		_roles.Changed -= ReplayRoles;
		_defaultRoleWatch?.Dispose();
	}

	// Every controls push reads the record, the run and the agent, so it runs apart from all their locks; one at a time,
	// so a push that read older state can never land after one that read newer.
	private void ReplayRoles() => _ = Background.Run(_ => Task.Run(() => {
		lock (_rolePush) Agent.ReplayControls();
	}));

	private readonly Lock _rolePush = new();

	// The stage's hold while one is in effect on the session's own conversation.
	private WorkflowHold? LiveHold =>
		Workflow.Execution is { Conversation: null } && Workflow.Current is { IsFinished: false, Hold: { } hold } ? hold : null;

	private AgentRolesWire RoleState(AgentControlState state) {
		var axes = state.Axes;
		var saved = AgentControls.Saved;
		var hold = LiveHold;
		// Under a hold the conversation is measured against the stage's agent, not against what was picked during it.
		var stock = new Dictionary<string, string>(saved?.Stock ?? [], StringComparer.Ordinal);
		if (hold is not null && Workflow.AgentOf(hold.Stage) is { } agent) {
			foreach (var (axis, value) in new AgentControlTargets(agent.Options, agent.Model).For(axes)) stock[axis] = value;
		}
		string[] changed = [.. axes.Where(axis => stock.TryGetValue(axis.Id, out string? value) && value != axis.Value).Select(axis => axis.Id)];
		string? role = hold?.Agent ?? saved?.Role;
		bool edited = axes.Any(axis => changed.Contains(axis.Id) && AgentControlRules.RoleSettable(axis));
		var switches = axes.Where(AgentControlRules.IsSwitch).ToArray();
		return new(
			role,
			_agentDefaults.DefaultRole,
			edited,
			changed,
			axes.FirstOrDefault(AgentControlRules.IsPlanControl)?.Id,
			axes.FirstOrDefault(AgentControlRules.IsFast)?.Id,
			[.. switches.Select(axis => axis.Id)],
			[.. switches.Where(axis => AgentControlRules.On(axis, axis.Value)).Select(axis => axis.Id)],
			AgentRoleCatalog.For(_agentProviderId, _roles, axes, id => _agentProviders.FindInfo(id)?.Name ?? id),
			hold is null ? null : $"The workflow stage is running on {hold.Agent}",
			DefaultRefusal(role, edited));
	}

	/// <summary>
	/// Puts the session on <paramref name="role"/>: its model, then its options, and every other control a role sets back
	/// to the provider's default: the saved one, else what the agent itself opened on.
	/// </summary>
	internal Task ApplyRoleAsync(string role) => ChangeRoleAsync(controls => {
		var agent = _agentDefaults.Role(_agentProviderId, role)
			?? throw new AgentControlException($"No role \"{role}\" runs on {_agentProviderId}.");
		var values = new Dictionary<string, string>(AgentControls.Saved?.Opened ?? [], StringComparer.Ordinal);
		foreach (var (axis, value) in _agentDefaults.Saved(_agentProviderId)) values[axis] = value;
		foreach (var (axis, value) in agent.Options) values[axis] = value;
		return (role, new AgentControlTargets(values, agent.Model), agent.Options.Keys.ToHashSet(StringComparer.Ordinal));
	});

	/// <summary>Returns every control a role sets to what it was when the role was applied.</summary>
	internal Task ResetToRoleAsync() => ChangeRoleAsync(_ => {
		var saved = AgentControls.Saved ?? throw new AgentControlException("This session has no role to reset to yet.");
		return (saved.Role, new AgentControlTargets(saved.Stock, null), []);
	});

	// Model first, since the options an agent offers depend on it; a value the role itself asks for must be offered,
	// and a default it merely falls back to is skipped when it isn't. A failure returns the session to its own values.
	private async Task ChangeRoleAsync(Func<IStructuredAgentControls, (string? Role, AgentControlTargets Targets, HashSet<string> Required)> plan) {
		await _controlGate.WaitAsync().ConfigureAwait(false);
		try {
			var controls = StageControls;
			if (LiveHold is { } hold) throw new AgentControlException($"The workflow stage is running on {hold.Agent}; change the role when it ends.");
			var (role, targets, required) = plan(controls);
			var before = controls.ControlState.Axes;
			try {
				var model = AgentControlRules.ModelAxis(before);
				if (targets.Model is { } wanted && (model is null || model.Options.All(option => option.Id != wanted))) {
					throw new AgentControlException(WorkflowAgentControls.Stale(wanted));
				}
				await controls.ApplyControlsAsync([.. Offered(targets, before.Where(axis => axis == model), required)]).ConfigureAwait(false);
				var axes = controls.ControlState.Axes;
				if (required.FirstOrDefault(id => axes.All(axis => axis.Id != id)) is { } unknown) {
					throw new AgentControlException($"The role sets option \"{unknown}\", which the agent doesn't advertise for this model.");
				}
				await controls.ApplyControlsAsync([.. Offered(targets, axes.Where(axis => axis.Category != model?.Category), required)]).ConfigureAwait(false);
			} catch {
				await controls.ApplyControlsAsync([.. before.Where(AgentControlRules.RoleSettable)
					.OrderBy(axis => axis.Category != "model").Select(axis => new AgentControlValue(axis.Id, axis.Value))]).ConfigureAwait(false);
				throw;
			}
			AgentControls.Applied(role, controls.ControlState.Axes);
		} finally {
			_controlGate.Release();
		}
	}

	private static IEnumerable<AgentControlValue> Offered(AgentControlTargets targets, IEnumerable<AgentControlAxis> axes, HashSet<string> required) {
		AgentControlAxis[] settable = [.. axes.Where(AgentControlRules.RoleSettable)];
		var values = targets.For(settable);
		return settable.Where(axis => values.TryGetValue(axis.Id, out string? value)
				&& (required.Contains(axis.Id) || axis.Options.Any(option => option.Id == value)))
			.Select(axis => new AgentControlValue(axis.Id, values[axis.Id]));
	}

	/// <summary>Saves the session's model and every other control a role sets as <paramref name="role"/>, and puts the session on it.</summary>
	internal async Task SaveRoleAsync(string role, bool replace) {
		await _controlGate.WaitAsync().ConfigureAwait(false);
		try {
			var axes = StageControls.ControlState.Axes;
			if (LiveHold is { } hold) throw new AgentControlException($"The workflow stage is running on {hold.Agent}; save a role when it ends.");
			var model = AgentControlRules.ModelAxis(axes) ?? throw new AgentControlException("This agent offers no model to save as a role.");
			if (!replace && _roles.Find(_agentProviderId, role) is not null) {
				throw new AgentControlException($"A role named \"{role}\" already exists.");
			}
			try {
				_roles.Set(_agentProviderId, new Dictionary<string, WorkflowRoleAgent> {
					[role] = new(_agentProviderId, model.Value, axes.Where(axis => axis != model && AgentControlRules.RoleSettable(axis))
						.ToDictionary(axis => axis.Id, axis => axis.Value, StringComparer.Ordinal)),
				});
			} catch (WorkflowException ex) {
				throw new AgentControlException(ex.Message);
			}
			AgentControls.Applied(role, axes);
		} finally {
			_controlGate.Release();
		}
	}

	/// <summary>
	/// Makes the session's role the one new sessions start on, and its permission mode theirs; never plan mode. Edited
	/// values aren't a role, so they become a default only once saved as one.
	/// </summary>
	internal async Task MakeDefaultAsync() {
		await _controlGate.WaitAsync().ConfigureAwait(false);
		try {
			var state = StageControls.ControlState;
			if (LiveHold is { } hold) throw new AgentControlException($"The workflow stage is running on {hold.Agent}; make a default when it ends.");
			var roles = RoleState(state);
			if (roles.NoDefault is { } refusal) throw new AgentControlException(refusal);
			_agentDefaults.Set(
				_agentProviderId,
				state.Axes.Where(axis => !AgentControlRules.RoleSettable(axis) && !AgentControlRules.Planning(axis))
					.ToDictionary(axis => axis.Id, axis => axis.Value, StringComparer.Ordinal),
				roles.Role);
		} finally {
			_controlGate.Release();
		}
	}

	private static string? DefaultRefusal(string? role, bool edited) =>
		role is null ? "This session is on no role; save it as one to make it the default."
		: edited ? $"This session differs from {role}; save it as a role, or reset it, to make it the default."
		: null;

	internal sealed record AgentRoleMessage(string Role);

	internal sealed record AgentSaveRoleMessage(string Role, bool Replace);
}
