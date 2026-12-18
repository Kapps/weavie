using Weavie.Core.Agents;
using Weavie.Core.Configuration;
using Weavie.Core.Sessions;
using Weavie.Core.Workflows;
using Weavie.Hosting.Agents;
using Weavie.Workflows;

namespace Weavie.Hosting;

// The session's role: what its controls are measured against, and the actions that change it. A role's values
// reach the agent like a workflow stage's, unsaved, and the session records them once the agent confirms.
public sealed partial class HostSession {
	/// <summary>The control values this session owns.</summary>
	internal SessionAgentControls AgentControls { get; }
	private readonly AgentControlDefaults _agentDefaults;
	private readonly WorkflowRoleStore _roles;
	private readonly AgentProviderRegistry _agentProviders;
	private readonly string _agentProviderId;

	private void WireAgentRoles() {
		Agent.Roles = RoleState;
		Agent.PushControls = ReplayRoles;
		AgentControls.Changed += ReplayRoles;
		Workflow.Changed += ReplayRoles;
		_roles.Changed += ReplayRoles;
	}

	private void UnwireAgentRoles() {
		AgentControls.Changed -= ReplayRoles;
		Workflow.Changed -= ReplayRoles;
		_roles.Changed -= ReplayRoles;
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
		var snapshot = _roles.Snapshot(_agentProviderId);
		string? role = hold?.Agent ?? saved?.Role;
		bool edited = Edited(axes, stock);
		var choice = _agentDefaults.Choice(_agentProviderId, snapshot, saved, axes, edited);
		var setup = snapshot.Start.Setup;
		var switches = axes.Where(AgentControlRules.IsSwitch).ToArray();
		return new(
			role,
			snapshot.DefaultRole,
			edited,
			changed,
			axes.FirstOrDefault(AgentControlRules.IsPlanControl)?.Id,
			axes.FirstOrDefault(AgentControlRules.IsFast)?.Id,
			axes.FirstOrDefault(AgentControlRules.Approval)?.Id,
			axes.FirstOrDefault(AgentControlRules.Sandbox)?.Id,
			[.. switches.Select(axis => axis.Id)],
			[.. switches.Where(axis => AgentControlRules.On(axis, axis.Value)).Select(axis => axis.Id)],
			AgentRoleCatalog.For(_agentProviderId, snapshot, axes, id => _agentProviders.FindInfo(id)?.Name ?? id),
			hold is null ? null : $"The workflow stage is running on {hold.Agent}",
			new(snapshot.Revision, ProviderName, setup?.Summary, setup is not null && setup.Matches(choice.Setup),
				choice.Link, choice.Setup?.Summary, choice.Changes));
	}

	private string ProviderName => _agentProviders.FindInfo(_agentProviderId)?.Name ?? _agentProviderId;

	private static bool Edited(IReadOnlyList<AgentControlAxis> axes, Dictionary<string, string> stock) =>
		axes.Any(axis => AgentControlRules.RoleSettable(axis) && stock.TryGetValue(axis.Id, out string? value) && value != axis.Value);

	internal Task ApplySetupAsync() => ChangeRoleAsync(_ => {
		var setup = _roles.Snapshot(_agentProviderId).Start.Setup ?? throw new AgentControlException("The default changed. Review the new default.");
		return (null, new AgentControlTargets(setup.Options, setup.Model), setup.Options.Keys.ToHashSet(StringComparer.Ordinal));
	});

	/// <summary>
	/// Puts the session on <paramref name="role"/>: its model, then its options, and every other control a role sets back
	/// to the provider's default: the saved one, else what the agent itself opened on.
	/// </summary>
	internal Task ApplyRoleAsync(string role) => ChangeRoleAsync(controls => {
		var snapshot = _roles.Snapshot(_agentProviderId);
		var agent = snapshot.Local(_agentProviderId, role)
			?? throw new AgentControlException($"No role \"{role}\" runs on {_agentProviderId}.");
		var values = new Dictionary<string, string>(AgentControls.Saved?.Opened ?? [], StringComparer.Ordinal);
		foreach (var (axis, control) in snapshot.Start.Controls) values[axis] = control.Value;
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
					throw new AgentControlException($"The saved preset sets option \"{unknown}\", which the agent doesn't advertise for this model.");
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

	internal Task<string> SaveRoleAsync(AgentSaveRoleMessage message) =>
		SaveControlsAsync(message.Review, (snapshot, choice, axes) => {
			var setup = _roles.SaveRole(_agentProviderId, message.Role, message.Replace, snapshot.Revision, choice);
			AgentControls.Applied(message.Role, axes);
			return $"Saved {setup.Summary} as {message.Role}.";
		});

	internal Task<string> MakeDefaultAsync(AgentControlReview review) =>
		SaveControlsAsync(review, (snapshot, choice, _) => {
			var setup = choice.Setup ?? throw new AgentControlException("This agent offers no model to make the default.");
			_roles.SetStart(_agentProviderId, snapshot.Revision, choice.Link, choice.ModelSettings());
			string role = choice.Link is { } name ? $" ({name})" : "";
			return $"New {ProviderName} sessions will use {setup.Summary}{role}.";
		});

	internal Task<string> SetDefaultPermissionsAsync(AgentControlReview review) =>
		SaveControlsAsync(review, (snapshot, choice, _) => {
			if (choice.Changes.Count == 0) throw new AgentControlException("There are no permission changes to save.");
			_roles.SetStart(_agentProviderId, snapshot.Revision, snapshot.DefaultRole, choice.PermissionSettings(snapshot.Start.Setup));
			return $"Saved permissions for new {ProviderName} sessions.";
		});

	private async Task<string> SaveControlsAsync(AgentControlReview review,
		Func<AgentRoleSnapshot, AgentDefaultChoice, IReadOnlyList<AgentControlAxis>, string> save) {
		await _controlGate.WaitAsync().ConfigureAwait(false);
		try {
			// An empty batch waits behind any picker changes the agent hasn't confirmed yet.
			await StageControls.ApplyControlsAsync([]).ConfigureAwait(false);
			if (LiveHold is { } hold) throw new AgentControlException($"The workflow stage is running on {hold.Agent}. Try again when it ends.");
			var axes = StageControls.ControlState.Axes;
			var saved = AgentControls.Saved ?? throw new AgentControlException("The session is still opening.");
			var snapshot = _roles.Snapshot(_agentProviderId);
			var choice = _agentDefaults.Choice(_agentProviderId, snapshot, saved, axes, Edited(axes, saved.Stock));
			if (review.Revision != snapshot.Revision || review.Link != choice.Link || review.Values.Count != axes.Count
				|| axes.Any(axis => review.Values.GetValueOrDefault(axis.Id) != axis.Value)) {
				throw new AgentControlException("The settings changed. Review the updated values and try again.");
			}
			return save(snapshot, choice, axes);
		} catch (WorkflowException ex) {
			throw new AgentControlException(ex.Message);
		} finally {
			_controlGate.Release();
		}
	}

	internal sealed record AgentRoleMessage(string Role);
	internal sealed record AgentControlReview(long Revision, string? Link, Dictionary<string, string> Values);
	internal sealed record AgentSaveRoleMessage(string Role, bool Replace, AgentControlReview Review);
}
