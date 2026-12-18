using Weavie.Core.Agents;

namespace Weavie.Hosting.Agents;

/// <summary>Builds provider-neutral agent control state (model / effort / Fast / mode / permissions / slash).</summary>
internal static class AgentControlsProtocol {
	public static AgentControlsMessage Message(AgentControlState state, AgentRolesWire roles) {
		ArgumentNullException.ThrowIfNull(state);
		ArgumentNullException.ThrowIfNull(roles);
		return new(new(
			state.Ready,
			state.Rewindable,
			state.Axes,
			roles,
			[.. state.Slash.Select(entry => new AgentSlashWire(
				entry.Id,
				entry.Name,
				entry.Description,
				entry.Kind switch {
					AgentSlashEntryKind.WeavieCommand => "weavieCommand",
					AgentSlashEntryKind.ProviderCommand => "providerCommand",
					AgentSlashEntryKind.McpPrompt => "mcpPrompt",
					_ => throw new InvalidOperationException($"Unknown slash entry kind '{entry.Kind}'."),
				},
				entry.CommandId,
				entry.InputHint,
				entry.InputName))]));
	}
}

internal sealed record AgentControlsMessage(AgentControlsState State);

internal sealed record AgentControlsState(
	bool Ready,
	bool Rewindable,
	IReadOnlyList<AgentControlAxis> Axes,
	AgentRolesWire Roles,
	IReadOnlyList<AgentSlashWire> Slash);

/// <summary>
/// The session's role and how its controls differ from it: <paramref name="Changed"/> lists the axis ids whose value is
/// not the role's, <paramref name="Edited"/> says one of them is a control a role sets, and <paramref name="Locked"/>
/// is why a role can't be picked now. <paramref name="Switches"/> are the on/off controls and <paramref name="On"/> those
/// switched on. Defaults describe the exact choice offered by the menu.
/// </summary>
internal sealed record AgentRolesWire(
	string? Role,
	string? DefaultRole,
	bool Edited,
	IReadOnlyList<string> Changed,
	string? Plan,
	string? Fast,
	string? Approval,
	string? Sandbox,
	IReadOnlyList<string> Switches,
	IReadOnlyList<string> On,
	IReadOnlyList<AgentRoleEntry> Available,
	string? Locked,
	AgentDefaultsWire? Defaults) {
	public static AgentRolesWire None { get; } = new(null, null, false, [], null, null, null, null, [], [], [], null, null);
}

internal sealed record AgentDefaultsWire(
	long Revision, string Provider, string? Setup, bool OnSetup, string? Link, string? Summary, IReadOnlyList<AgentPermissionChange> Permissions);

internal sealed record AgentSlashWire(
	string Id,
	string Name,
	string? Description,
	string Kind,
	string? CommandId,
	string? InputHint,
	string? InputName);
