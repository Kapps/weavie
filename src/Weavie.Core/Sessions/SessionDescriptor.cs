using Weavie.Core.Configuration;
using Weavie.Core.Editor;

namespace Weavie.Core.Sessions;

/// <summary>
/// The persisted description of one session in a workspace. Runtime status is not persisted — it is derived
/// live by <see cref="SessionStatusMachine"/>.
/// </summary>
public sealed record SessionDescriptor {
	/// <summary>This session's stable identity.</summary>
	public required SessionId Id { get; init; }

	/// <summary>The session's branch name, or its folder's when no branch is checked out there.</summary>
	public required string Label { get; init; }

	/// <summary>The name the session was given, or <c>null</c> when it goes by its branch.</summary>
	public string? Name { get; set; }

	/// <summary>When the agent last started or finished work in this session, or <c>null</c> if it never has.</summary>
	public required DateTimeOffset? LastActiveAt { get; init; }

	/// <summary>Whether a turn finished in this session that the user hasn't viewed since.</summary>
	public required bool Unseen { get; init; }

	/// <summary>The session's working directory.</summary>
	public required string WorktreePath { get; init; }

	/// <summary>The documents folder inherited from the session that created this one, if any.</summary>
	public string? WorkflowDocumentsDirectory { get; set; }

	/// <summary>The home of the device the session belongs to; <c>null</c> when that is this host.</summary>
	public DeviceIdentity? Device { get; set; }

	/// <summary>Whether this session had a live backend at last persist — the flag a reopen restores (loading + <c>--resume</c>ing it).</summary>
	public required bool Loaded { get; init; }

	/// <summary>The agent provider persisted with this session.</summary>
	public required string AgentProviderId { get; init; }

	/// <summary>The agent control values this session owns, or <c>null</c> before its first conversation opened.</summary>
	public SessionAgentControlsRecord? AgentControls { get; set; }

	/// <summary>The editor tabs and view state restored when this session loads.</summary>
	public required EditorSession EditorSession { get; init; }

	/// <summary>The ordered shell terminal tabs restored with this session.</summary>
	public required IReadOnlyList<string> ShellTerminals { get; init; }
}
