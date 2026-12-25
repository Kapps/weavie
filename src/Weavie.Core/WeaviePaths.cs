using Weavie.Core.Workspaces;

namespace Weavie.Core;

/// <summary>
/// Single source of truth for Weavie's on-disk locations: every subsystem resolves its path from here so
/// nothing hardcodes its own. All Weavie data lives under the Weavie root, <c>~/.weavie</c>.
/// </summary>
public static class WeaviePaths {
	/// <summary>
	/// The Weavie root — the user's home directory plus <c>.weavie</c> (e.g. <c>~/.weavie</c>), unless
	/// <c>WEAVIE_ROOT</c> overrides it. Relative paths are resolved against the host's startup directory so child
	/// processes use the same root from any workspace. The override is a bootstrap relocation seam (it can't
	/// be a setting — settings live under this root): the test harness points it at a throwaway dir so a run never
	/// reads or writes the developer's real config, which on Windows <c>$HOME</c> can't redirect (the user-profile
	/// known folder ignores it).
	/// </summary>
	public static string Root { get; } = ResolveRoot();

	private static string ResolveRoot() {
		string? overrideRoot = Environment.GetEnvironmentVariable("WEAVIE_ROOT");
		return string.IsNullOrEmpty(overrideRoot)
			? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".weavie")
			: Path.GetFullPath(overrideRoot);
	}

	/// <summary>Where user settings live: <c>~/.weavie/settings</c>.</summary>
	public static string Settings { get; } = Path.Combine(Root, "settings");

	/// <summary>The user settings file: <c>~/.weavie/settings.toml</c>.</summary>
	public static string SettingsFile { get; } = Path.Combine(Root, "settings.toml");

	/// <summary>This root's stable identity (<c>~/.weavie/device.json</c>), named by the pages it serves.</summary>
	public static string DeviceFile { get; } = Path.Combine(Root, "device.json");

	/// <summary>The user keybindings file: <c>~/.weavie/keybindings.json</c> (a list of {key, command, args?, when?} records).</summary>
	public static string KeybindingsFile { get; } = Path.Combine(Root, "keybindings.json");

	/// <summary>The single-window layout (pane tree + window geometry): <c>~/.weavie/layout.json</c>. Backs the default store; per-workspace layouts live under <see cref="Workspaces"/>.</summary>
	public static string LayoutFile { get; } = Path.Combine(Root, "layout.json");

	/// <summary>Root for per-workspace state (each workspace's layout + window geometry): <c>~/.weavie/workspaces</c>.</summary>
	public static string Workspaces { get; } = Path.Combine(Root, "workspaces");

	/// <summary>The persisted most-recently-opened workspace list: <c>~/.weavie/recents.json</c>.</summary>
	public static string RecentsFile { get; } = Path.Combine(Root, "recents.json");

	/// <summary>The folders this machine's runner has opened, kept apart from the desktop app's recents: <c>~/.weavie/runner-workspaces.json</c>.</summary>
	public static string RunnerWorkspacesFile { get; } = Path.Combine(Root, "runner-workspaces.json");

	/// <summary>
	/// The Claude session id per working directory: <c>~/.weavie/claude-sessions.json</c>, so a reopened session
	/// resumes its prior conversation. App-global. See <see cref="Sessions.ClaudeSessionStore"/>.
	/// </summary>
	public static string ClaudeSessionsFile { get; } = Path.Combine(Root, "claude-sessions.json");

	/// <summary>The private ACP display and continuation database: <c>~/.weavie/acp-conversations.db</c>.</summary>
	public static string AcpSessionsFile { get; } = Path.Combine(Root, "acp-conversations.db");

	/// <summary>Provider defaults to move into the role store on first open at <c>~/.weavie/acp-controls.json</c>.</summary>
	public static string AcpControlsFile { get; } = Path.Combine(Root, "acp-controls.json");

	/// <summary>The user's workflow roles, by provider: <c>~/.weavie/workflow-roles.json</c>.</summary>
	public static string WorkflowRolesFile { get; } = Path.Combine(Root, "workflow-roles.json");

	/// <summary>Root for ACP registry installations and custom launch profiles.</summary>
	public static string AcpRoot { get; } = Path.Combine(Root, "acp");

	/// <summary>Installed ACP registry launch recipes: <c>~/.weavie/acp/installations.json</c>.</summary>
	public static string AcpInstallationsFile { get; } = Path.Combine(AcpRoot, "installations.json");

	/// <summary>User-defined ACP launch profiles: <c>~/.weavie/acp/custom.json</c>.</summary>
	public static string AcpCustomAgentsFile { get; } = Path.Combine(AcpRoot, "custom.json");

	/// <summary>Downloaded ACP binary packages: <c>~/.weavie/acp/packages</c>.</summary>
	public static string AcpPackages { get; } = Path.Combine(AcpRoot, "packages");

	/// <summary>The empty folder, outside every repository, where the connector helper for <paramref name="providerId"/> runs.</summary>
	public static string ConnectorHelperFolder(string providerId) => Path.Combine(AcpRoot, "connector-helpers", providerId);

	/// <summary>
	/// The registered remote agents: <c>~/.weavie/remote-agents.json</c>. Its own file, never settings.toml — it
	/// holds bearer tokens, so it stays off the Claude-facing settings surface. See <see cref="Remote.RemoteAgentStore"/>.
	/// </summary>
	public static string RemoteAgentsFile { get; } = Path.Combine(Root, "remote-agents.json");

	/// <summary>
	/// The session rail's app-global UI state (panel layout):
	/// <c>~/.weavie/rail-state.json</c>. Runtime UI state, never settings.toml. See <see cref="Sessions.RailStateStore"/>.
	/// </summary>
	public static string RailStateFile { get; } = Path.Combine(Root, "rail-state.json");

	/// <summary>
	/// The find-in-files panel's sticky UI state (match options, include/exclude globs, recent search terms):
	/// <c>~/.weavie/search-state.json</c>. Runtime UI state, never settings.toml. See <see cref="Search.SearchStateStore"/>.
	/// </summary>
	public static string SearchStateFile { get; } = Path.Combine(Root, "search-state.json");

	/// <summary>
	/// The session overview's app-global collapsed sections: <c>~/.weavie/review-overview-state.json</c>. Runtime UI
	/// state, never settings.toml. See <see cref="Review.ReviewOverviewStateStore"/>.
	/// </summary>
	public static string ReviewOverviewStateFile { get; } = Path.Combine(Root, "review-overview-state.json");

	/// <summary>The per-theme color overrides document (spec §6): <c>~/.weavie/theme-overrides.json</c>. Its own file, never part of settings.toml.</summary>
	public static string ThemeOverridesFile { get; } = Path.Combine(Root, "theme-overrides.json");

	/// <summary>The secrets Weavie holds (API keys, access tokens), one owner-only file per service: <c>~/.weavie/credentials</c>.</summary>
	public static string CredentialsDir { get; } = Path.Combine(Root, "credentials");

	/// <summary>Where installed and built-in themes live: <c>~/.weavie/themes</c>.</summary>
	public static string Themes { get; } = Path.Combine(Root, "themes");

	/// <summary>The user's personal workflow files (<c>~/.weavie/workflows/*.yaml</c>).</summary>
	public static string WorkflowsDir { get; } = Path.Combine(Root, "workflows");

	/// <summary>A repository's own workflows, under <paramref name="worktree"/>.</summary>
	public static string RepositoryWorkflowsDir(string worktree) => Path.Combine(worktree, ".weavie", "workflows");

	/// <summary>The user's personal script library (<c>~/.weavie/scripts/&lt;name&gt;/SCRIPT.md</c>).</summary>
	public static string ScriptsDir { get; } = Path.Combine(Root, "scripts");

	/// <summary>A repository's own script library, under <paramref name="worktree"/>.</summary>
	public static string RepositoryScriptsDir(string worktree) => Path.Combine(worktree, ".weavie", "scripts");

	/// <summary>Root for host-internal caches (e.g. the WebView2 user-data folder): <c>~/.weavie/internals</c>.</summary>
	public static string Internals { get; } = Path.Combine(Root, "internals");

	/// <summary>Where host diagnostics and crash reports are written: <c>~/.weavie/logs</c>.</summary>
	public static string Logs { get; } = Path.Combine(Root, "logs");

	/// <summary>The live append target for unhandled-crash reports: <c>~/.weavie/logs/last-crash.log</c>.</summary>
	public static string LastCrashFile { get; } = LastCrashFileIn(Logs);

	/// <summary>The prior run's crash report, rotated here once it's surfaced: <c>~/.weavie/logs/previous-crash.log</c>.</summary>
	public static string PreviousCrashFile { get; } = PreviousCrashFileIn(Logs);

	/// <summary><see cref="LastCrashFile"/>, for a process that keeps its own in <paramref name="folder"/>.</summary>
	public static string LastCrashFileIn(string folder) => Path.Combine(folder, "last-crash.log");

	/// <summary><see cref="PreviousCrashFile"/>, for a process that keeps its own in <paramref name="folder"/>.</summary>
	public static string PreviousCrashFileIn(string folder) => Path.Combine(folder, "previous-crash.log");

	/// <summary>A unique console log for this host process, preserved across subsequent launches.</summary>
	public static string HostLogFile { get; } = Path.Combine(Logs,
		$"{Diagnostics.HostLogRetention.Prefix}{DateTime.UtcNow.ToString(Diagnostics.HostLogRetention.TimestampFormat, System.Globalization.CultureInfo.InvariantCulture)}-{Environment.ProcessId}.log");

	/// <summary>How the running session ends, stamped on the way out: <c>~/.weavie/logs/last-exit.log</c>.</summary>
	public static string ExitJournalFile { get; } = Path.Combine(Logs, "last-exit.log");

	/// <summary>
	/// A named host-internal cache folder under <see cref="Internals"/>,
	/// e.g. <c>Internal("webview2")</c> → <c>~/.weavie/internals/webview2</c>.
	/// </summary>
	public static string Internal(string name) => Path.Combine(Internals, name);

	/// <summary>A workspace's state folder, keyed by its <see cref="WorkspaceId"/>: <c>~/.weavie/workspaces/&lt;id&gt;</c>.</summary>
	public static string WorkspaceDir(WorkspaceId id) => Path.Combine(Workspaces, id.Value);

	/// <summary>A workspace's pane layout + window geometry: <c>~/.weavie/workspaces/&lt;id&gt;/layout.json</c>.</summary>
	public static string WorkspaceLayoutFile(WorkspaceId id) => Path.Combine(WorkspaceDir(id), "layout.json");

	/// <summary>
	/// Where a workspace was left (its selected session and last-used machine):
	/// <c>~/.weavie/workspaces/&lt;id&gt;/rail-state.json</c>. See <see cref="Sessions.WorkspaceRailStore"/>.
	/// </summary>
	public static string WorkspaceRailStateFile(WorkspaceId id) => Path.Combine(WorkspaceDir(id), "rail-state.json");

	/// <summary>A workspace's learned command choices.</summary>
	public static string WorkspaceCommandUsageFile(WorkspaceId id) => Path.Combine(WorkspaceDir(id), "command-usage.json");

	/// <summary>A workspace's frecency-ranked recent files (the omnibar's Recent section): <c>~/.weavie/workspaces/&lt;id&gt;/recent-files.json</c>.</summary>
	public static string WorkspaceRecentFilesFile(WorkspaceId id) => Path.Combine(WorkspaceDir(id), "recent-files.json");

	/// <summary>
	/// A workspace's scratch (untitled-buffer) directory: <c>~/.weavie/workspaces/&lt;id&gt;/scratch</c>. New
	/// files live here outside the workspace, so they never reach the file tree, index, git, or Claude until
	/// saved under a real name. See <see cref="Editor.ScratchStore"/>.
	/// </summary>
	public static string WorkspaceScratchDir(WorkspaceId id) => Path.Combine(WorkspaceDir(id), "scratch");

	/// <summary>
	/// A workspace's pasted-image directory: <c>~/.weavie/workspaces/&lt;id&gt;/pasted-images</c> (each session in
	/// its own worktree-keyed subdir). An image pasted into Claude is written here and its path injected into the
	/// prompt; the files never reach the tree, index, git, or a real name, and are wiped on session unload. See
	/// <see cref="Editor.PastedImageStore"/>.
	/// </summary>
	public static string WorkspacePastedImagesDir(WorkspaceId id) => Path.Combine(WorkspaceDir(id), "pasted-images");

	/// <summary>
	/// A workspace's per-session git worktrees: <c>~/.weavie/workspaces/&lt;id&gt;/worktrees</c>. Outside the
	/// repo so they never appear in the project tree and cleanup stays scoped per workspace.
	/// </summary>
	public static string WorkspaceWorktreesDir(WorkspaceId id) => Path.Combine(WorkspaceDir(id), "worktrees");

	/// <summary>
	/// The registry of worktrees Weavie created for a workspace: <c>~/.weavie/workspaces/&lt;id&gt;/worktrees.json</c>.
	/// Backbone of the "no leaked worktrees" guarantee, reconciled against <c>git worktree list</c> on every
	/// load. See <see cref="Worktrees.WorktreeRegistry"/>.
	/// </summary>
	public static string WorkspaceWorktreesFile(WorkspaceId id) => Path.Combine(WorkspaceDir(id), "worktrees.json");

	/// <summary>
	/// The per-workspace record of suggestions dismissed forever ("don't ask again"):
	/// <c>~/.weavie/workspaces/&lt;id&gt;/suggestions.json</c>. See <see cref="Suggestions.SuggestionDismissals"/>.
	/// </summary>
	public static string WorkspaceSuggestionsFile(WorkspaceId id) => Path.Combine(WorkspaceDir(id), "suggestions.json");

	/// <summary>A run's shared documents, retained independently of its sessions and worktrees.</summary>
	public static string WorkspaceWorkflowDocumentsDir(WorkspaceId id) => Path.Combine(WorkspaceDir(id), "workflow-documents");

	/// <summary>The persisted run for one session worktree.</summary>
	public static string WorkspaceWorkflowRunFile(WorkspaceId id) => Path.Combine(WorkspaceDir(id), "workflow-run.json");

	/// <summary>The armed scripts and pending wakes for one session worktree.</summary>
	public static string WorkspaceArmedScriptsFile(WorkspaceId id) => Path.Combine(WorkspaceDir(id), "armed-scripts.json");

	/// <summary>The copies of library entries the scripts of one session worktree run from, one folder per script id.</summary>
	public static string WorkspaceScriptCopiesDir(WorkspaceId id) => Path.Combine(WorkspaceDir(id), "script-copies");

	/// <summary>The workspace's archive of armed script entry-file revisions.</summary>
	public static string WorkspaceScriptSourcesDir(WorkspaceId id) => Path.Combine(WorkspaceDir(id), "script-sources");

	/// <summary>Every session deleted from a workspace, and why: <c>~/.weavie/workspaces/&lt;id&gt;/deleted-sessions.json</c>.</summary>
	public static string WorkspaceDeletedSessionsFile(WorkspaceId id) => Path.Combine(WorkspaceDir(id), "deleted-sessions.json");

	/// <summary>A workspace's recent answered workflow decisions: <c>~/.weavie/workspaces/&lt;id&gt;/decision-history.json</c>.</summary>
	public static string WorkspaceDecisionHistoryFile(WorkspaceId id) => Path.Combine(WorkspaceDir(id), "decision-history.json");

	/// <summary>
	/// A workspace's recorded post-turn corrections (JSONL ring, oldest first):
	/// <c>~/.weavie/workspaces/&lt;id&gt;/corrections.jsonl</c>. See <see cref="Corrections.CorrectionCorpus"/>.
	/// </summary>
	public static string WorkspaceCorrectionsFile(WorkspaceId id) => Path.Combine(WorkspaceDir(id), "corrections.jsonl");

	/// <summary>
	/// A workspace's persisted session set (the sessions and which was active):
	/// <c>~/.weavie/workspaces/&lt;id&gt;/sessions.json</c>. Lets a workspace reopen with the same sessions
	/// bound to the same worktrees. See <see cref="Sessions.SessionStore"/>.
	/// </summary>
	public static string WorkspaceSessionsFile(WorkspaceId id) => Path.Combine(WorkspaceDir(id), "sessions.json");

	/// <summary>
	/// A workspace's settings overlay: <c>~/.weavie/workspaces/&lt;id&gt;/settings.toml</c>. Workspace-scoped
	/// settings (test.profile, worktree.*) live here, outside the repo, so a cloned repo can't ship an auto-run
	/// setup command and configuring a workspace never touches source control.
	/// </summary>
	public static string WorkspaceSettingsFile(WorkspaceId id) => Path.Combine(WorkspaceDir(id), "settings.toml");

	/// <summary>
	/// A workspace's per-session terminal scrollback logs: <c>~/.weavie/workspaces/&lt;id&gt;/terminal-logs</c>.
	/// One capped append log per (worktree, pane) lets a re-attaching client replay a coherent shell screen
	/// instead of a blank pane. See <see cref="Terminal.ScrollbackLog"/>.
	/// </summary>
	public static string WorkspaceTerminalLogsDir(WorkspaceId id) => Path.Combine(WorkspaceDir(id), "terminal-logs");

	/// <summary>
	/// The scrollback log for one session's terminal pane:
	/// <c>~/.weavie/workspaces/&lt;id&gt;/terminal-logs/&lt;worktreeDigest&gt;-&lt;pane&gt;.log</c>. Keyed by a
	/// stable worktree-path digest (not the session's ephemeral id) so a worktree resumes the same log.
	/// </summary>
	/// <param name="id">The workspace whose terminal-logs directory holds the file.</param>
	/// <param name="worktreeDigest">A stable digest of the session's worktree path (e.g. <see cref="WorkspaceId.ForPath"/>).</param>
	/// <param name="pane">The terminal session tag (e.g. <c>shell</c>).</param>
	public static string WorkspaceTerminalLogFile(WorkspaceId id, string worktreeDigest, string pane) =>
		Path.Combine(WorkspaceTerminalLogsDir(id), $"{worktreeDigest}-{pane}.log");
}
