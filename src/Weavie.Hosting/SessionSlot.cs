using Weavie.Core.Editor;
using Weavie.Core.Sessions;
using Weavie.Core.Workspaces;

namespace Weavie.Hosting;

/// <summary>
/// One entry on the session rail: a checkout, loaded (a running
/// <see cref="HostSession"/>) or dormant (just the worktree on disk, shown faded, loaded on click). The
/// <see cref="Id"/> is stable and independent of any <see cref="HostSession"/> so a chip keeps its place.
/// </summary>
public sealed class SessionSlot {
	/// <summary>Stable rail identity, independent of a live runtime incarnation and of the branch checked out.</summary>
	public string Id => IdFor(WorktreePath);

	/// <summary>The id of the slot rooted at <paramref name="worktreePath"/>: one checkout is one session.</summary>
	public static string IdFor(string worktreePath) => WorkspaceId.ForPath(worktreePath).Value;

	/// <summary>Branch (or folder leaf) name.</summary>
	public required string BranchLabel { get; init; }

	/// <summary>The name the session was given, or <c>null</c> when it goes by its branch.</summary>
	public string? Name { get; set; }

	/// <summary>What messages call the session: its given name, else its branch.</summary>
	public string Label => Name ?? BranchLabel;

	/// <summary>What the switcher calls the session: its given name, else its branch's readable name.</summary>
	public string Title => Name ?? SessionName.Title(BranchLabel);

	/// <summary>When the agent last started or finished work here, or <c>null</c> if it never has.</summary>
	public DateTimeOffset? LastActiveAt { get; set; }

	/// <summary>A turn finished here that no client has viewed since.</summary>
	public bool Unseen { get; set; }

	/// <summary>The repo this checkout belongs to.</summary>
	public required Repo Repo { get; init; }

	/// <summary>The directory a <see cref="HostSession"/> is (or would be) rooted at.</summary>
	public required string WorktreePath { get; init; }

	/// <summary>The documents folder inherited from the session that created this one, if any.</summary>
	public string? WorkflowDocumentsDirectory { get; set; }

	/// <summary>The provider this session uses. Existing sessions default to Claude.</summary>
	public required string AgentProviderId { get; set; }

	/// <summary>The agent control values this session owns, across its conversations and live backends.</summary>
	public required SessionAgentControls AgentControls { get; set; }

	/// <summary>The device the session belongs to.</summary>
	public required SessionDevice Device { get; init; }

	/// <summary>The live backend, or <c>null</c> when this slot is unloaded (dormant).</summary>
	public HostSession? Session { get; set; }

	/// <summary>The editor state restored when this slot is loaded.</summary>
	public required EditorSession EditorSession { get; set; }

	/// <summary>The ordered shell terminal tabs restored when this slot is loaded.</summary>
	public required IReadOnlyList<string> ShellTerminals { get; set; }

	/// <summary>
	/// Set when git couldn't place this checkout in a repo at startup: the slot is only listed, and loads nothing
	/// until a later start finds its repository.
	/// </summary>
	public LostRepository? Lost { get; init; }

	/// <summary>True when the slot has a live backend.</summary>
	public bool Loaded => Session is not null;

	/// <summary>Serializes this slot's lifecycle work (load, unload, delete, recreate) without blocking other slots.</summary>
	internal SemaphoreSlim Lifecycle { get; } = new(1, 1);
}

/// <summary>Why git couldn't place a saved session's checkout, and whether the session was loaded when saved.</summary>
public sealed record LostRepository(string Reason, bool Loaded);
