using Weavie.Core.Processes;
using Weavie.Core.Workspaces;

namespace Weavie.Runner;

/// <summary>
/// One multi-session <c>Weavie.Headless</c> worker for a workspace. A single worker hosts every worktree session via
/// the shared <c>HostCore</c> (no process per session). It listens on loopback only; clients reach it through the
/// runner at <see cref="Path"/>. See docs/specs/remote-sessions.md.
/// </summary>
public sealed class WorkspaceBackend {
	/// <summary>The id of the worker that serves the home screen.</summary>
	public const string HomeId = "home";

	/// <summary>The folder the worker serves, or null for the one that serves the home screen.</summary>
	public required string? WorkspaceRoot { get; init; }

	/// <summary>The workspace's id, which its state on disk is also filed under.</summary>
	public string Id => WorkspaceRoot is { } folder ? IdOf(folder) : HomeId;

	/// <summary>Where the runner serves this worker, ending in a slash.</summary>
	public string Path => $"{WorkerForwarder.Prefix}/{Id}/";

	/// <summary>What the runner's own pages and log call the worker.</summary>
	public string Label => WorkspaceRoot is { } folder ? WorkspaceNaming.Label(folder) : "Home";

	/// <summary>
	/// The port the worker headless listens on. Mutable: <c>AllocatePort()</c>'s bind-then-release is a
	/// reservation, not a hold, so <see cref="HeadlessLauncher"/> repicks it before a launch that would find
	/// another listener already on it.
	/// </summary>
	public required int Port { get; set; }

	/// <summary>The executable the worker last launched from, whose version must stay installed while it runs.</summary>
	public string? Executable { get; set; }

	/// <summary>The token gating the worker's bridge.</summary>
	public required string Token { get; init; }

	/// <summary>
	/// The supervisor generation whose worker accepted a drain request. That worker stops listening once it commits to
	/// exit, so its refused connections mean it is exiting, not hung.
	/// </summary>
	public long DrainedGeneration {
		get => Volatile.Read(ref field);
		set => Volatile.Write(ref field, value);
	}

	/// <summary>The worker's process supervisor (owns launch/restart/teardown). Set right after construction.</summary>
	public ProcessSupervisor? Supervisor { get; set; }

	/// <summary>The id of the workspace in <paramref name="folder"/>.</summary>
	public static string IdOf(string folder) => WorkspaceId.ForPath(folder).Value;

	/// <summary>Where the runner serves the workspace in <paramref name="folder"/>.</summary>
	public static string PathOf(string folder) => $"{WorkerForwarder.Prefix}/{IdOf(folder)}/";

	/// <summary>A coarse client-facing status derived from the supervisor state.</summary>
	public string Status => Supervisor?.State switch {
		SupervisorState.Running => "running",
		SupervisorState.BackingOff => "starting",
		SupervisorState.Failed => "failed",
		SupervisorState.Idle => "stopped",
		_ => "starting",
	};
}
