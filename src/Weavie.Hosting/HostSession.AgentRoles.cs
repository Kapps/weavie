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
		AgentControls.Changed += ReplayRoles;
		Workflow.Changed += ReplayRoles;
		_defaultRoleWatch = _settings.Subscribe(AgentSettings.DefaultRole, _ => ReplayRoles());
	}

	private void UnwireAgentRoles() {
		AgentControls.Changed -= ReplayRoles;
		_defaultRoleWatch?.Dispose();
	}

	// The record changes under the conversation's gate and a run under its own, so the push that reads both runs apart from either.
	private void ReplayRoles() => _ = Background.Run(_ => Task.Run(Agent.ReplayControls));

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
		return new(
			hold?.Agent ?? saved?.Role,
			_agentDefaults.DefaultRole,
			axes.Any(axis => changed.Contains(axis.Id) && AgentControlRules.RoleSettable(axis)),
			changed,
			axes.FirstOrDefault(AgentControlRules.IsPlanControl)?.Id,
			axes.FirstOrDefault(AgentControlRules.IsFast)?.Id,
			AgentRoleCatalog.For(_agentProviderId, _roles, axes, id => _agentProviders.FindInfo(id)?.Name ?? id),
			hold is null ? null : $"The workflow stage is running on {hold.Agent}");
	}

	/// <summary>Puts the session on <paramref name="role"/>: its model, then its options, and every other control a role sets back to the default.</summary>
	internal Task ApplyRoleAsync(string role) => ChangeRoleAsync(controls => {
		var agent = _agentDefaults.Role(_agentProviderId, role)
			?? throw new AgentControlException($"No role \"{role}\" runs on {_agentProviderId}.");
		var defaults = _agentDefaults.Saved(_agentProviderId);
		return (role, new AgentControlTargets(
			new Dictionary<string, string>(defaults.Where(entry => !agent.Options.ContainsKey(entry.Key)).Concat(agent.Options), StringComparer.Ordinal),
			agent.Model), agent.Options.Keys.ToHashSet(StringComparer.Ordinal));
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

	/// <summary>Makes new sessions of this provider start as this one stands: its role when unedited, and its values; never in plan mode.</summary>
	internal async Task MakeDefaultAsync() {
		await _controlGate.WaitAsync().ConfigureAwait(false);
		try {
			var state = StageControls.ControlState;
			if (LiveHold is { } hold) throw new AgentControlException($"The workflow stage is running on {hold.Agent}; make a default when it ends.");
			var roles = RoleState(state);
			_agentDefaults.Set(
				_agentProviderId,
				state.Axes.Where(axis => !AgentControlRules.Planning(axis)).ToDictionary(axis => axis.Id, axis => axis.Value, StringComparer.Ordinal),
				roles.Edited ? null : roles.Role);
		} finally {
			_controlGate.Release();
		}
	}

	internal sealed record AgentRoleMessage(string Role);

	internal sealed record AgentSaveRoleMessage(string Role, bool Replace);
}
