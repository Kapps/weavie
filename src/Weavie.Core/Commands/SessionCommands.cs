using System.Text.Json;
using Weavie.Core.Sessions;

namespace Weavie.Core.Commands;

/// <summary>
/// Declares the multi-session commands and wires the Core-handled ones (new / fork / unload / delete) to a
/// host's <see cref="ISessionHost"/>; the switch commands (next / prev / switch) run in the web (the rail).
/// Declarations live in Core so every trigger sees them. See <c>docs/specs/multi-session-and-worktrees.md</c>.
/// </summary>
public static class SessionCommands {
	private const string NewSessionInputExecutionLane = "weavie.session.input";
	private const string LifecycleExecutionLane = "weavie.session.lifecycle";

	/// <summary>Creates a new session on its own worktree + branch (args <c>branch</c>/<c>base</c>/<c>prompt</c>); the programmatic entry.</summary>
	public const string NewSession = "weavie.session.new";

	/// <summary>Shows the shared Sessions UI; <c>$mod+Shift+n</c>.</summary>
	public const string ShowSessions = "weavie.session.show";

	/// <summary>Opens or closes the session panel beside the rail.</summary>
	public const string ToggleSessionPanel = "weavie.session.panel";

	/// <summary>Docks the session panel open beside the rail, or undocks it.</summary>
	public const string PinSessionPanel = "weavie.session.panelPin";

	/// <summary>Folds or unfolds parked (unloaded) sessions in the rail and the session panel.</summary>
	public const string ToggleParkedSessions = "weavie.session.toggleParked";

	/// <summary>Submits the focused new-session composer; <c>Shift+Enter</c>.</summary>
	public const string SubmitNewSession = "weavie.session.submitNew";

	/// <summary>Pastes the local clipboard into the focused new-session composer; <c>Ctrl+V</c> / <c>⌘V</c>.</summary>
	public const string PasteNewSession = "weavie.session.pasteNew";

	/// <summary>Reconsider the workflow suggested for the new-session prompt.</summary>
	public const string ResuggestWorkflow = "weavie.session.resuggestWorkflow";

	/// <summary>Re-runs the new-session composer's branch suggestion against the prompt as it now reads. Unbound.</summary>
	public const string ResuggestBranch = "weavie.session.resuggestBranch";

	/// <summary>Opens the pull-request picker (check out a PR's branch as a session) in the UI; <c>$mod+Shift+r</c>.</summary>
	public const string OpenPr = "weavie.pr.open";

	/// <summary>Opens the active branch's detected pull request in the browser; <c>$mod+Shift+g</c>.</summary>
	public const string OpenCurrentPr = "weavie.pr.openCurrent";

	/// <summary>Forks the invoking session into a new worktree off its HEAD (args <c>branch</c>/<c>handoff</c>).</summary>
	public const string ForkSession = "weavie.session.fork";

	/// <summary>Switches to the next session on the rail; <c>ctrl+Tab</c> whenever the editor isn't focused.</summary>
	public const string NextSession = "weavie.session.next";

	/// <summary>Switches to the previous session on the rail; <c>ctrl+Shift+Tab</c> whenever the editor isn't focused.</summary>
	public const string PrevSession = "weavie.session.prev";

	/// <summary>Focuses a session by <c>id</c> (+ optional <c>backendId</c>/<c>incarnation</c>); the notification click-through target. Web-handled.</summary>
	public const string FocusSession = "weavie.session.focus";

	/// <summary>Switches to the Nth session on the rail (1-based); bound to <c>ctrl+Shift+1..9</c>, dispatched with <c>{ "index": N }</c>.</summary>
	public const string SelectSessionByIndex = "weavie.session.selectByIndex";

	/// <summary>The argument that lets a command stop the session's running background work; it refuses otherwise.</summary>
	public const string StopBackgroundWorkArg =
		"\"stopBackgroundWork\":{\"type\":\"boolean\",\"description\":\"Stop running subagents and background tasks; "
		+ "without it the command refuses and lists them\"}";

	/// <summary>Recreates a named session with a fresh agent conversation.</summary>
	public const string RecreateSession = "weavie.session.recreate";

	/// <summary>Replaces a session's backend, resuming its conversation and keeping each page's unsaved edits.</summary>
	public const string ReloadSession = "weavie.session.reload";

	/// <summary>Confirms and reloads a session: the selected one, or the <c>id</c> arg.</summary>
	public const string ReloadSessionPrompt = "weavie.session.reloadPrompt";

	/// <summary>Cancels a running operation (arg <c>id</c>) from its "still running" notice.</summary>
	public const string CancelOperation = "weavie.operation.cancel";

	/// <summary>Opens the agent picker and recreation confirmation.</summary>
	public const string RecreateSessionPrompt = "weavie.session.recreatePrompt";

	/// <summary>Loads a dormant session's backend in the background (arg <c>id</c>) without switching the page to it.</summary>
	public const string LoadSession = "weavie.session.load";

	/// <summary>Unloads the invoking session, or the <c>id</c> arg, into a dormant chip while keeping its worktree.</summary>
	public const string UnloadSession = "weavie.session.unload";

	/// <summary>Stops the setup or teardown command running in the worktree of the invoking session, or of the <c>id</c> arg.</summary>
	public const string StopSetup = "weavie.session.stopSetup";

	/// <summary>Runs the repo's setup command again in the worktree of the invoking session, or of the <c>id</c> arg.</summary>
	public const string RunSetup = "weavie.session.runSetup";

	/// <summary>Opens the session on the workspace's home folder: the way back after that session was deleted.</summary>
	public const string OpenHomeSession = "weavie.session.openHome";

	/// <summary>Stops offering a repo (arg <c>repo</c>, its path) in the new-session Repository list.</summary>
	public const string ForgetRepo = "weavie.session.forgetRepo";

	/// <summary>Deletes the invoking session, or the <c>id</c> arg. Its worktree is removed, branch kept; a folder Weavie did not make is kept.</summary>
	public const string DeleteSession = "weavie.session.delete";

	/// <summary>Opens the interactive delete confirmation in the UI (arg <c>id</c>; defaults to the selected session).</summary>
	public const string DeleteSessionPrompt = "weavie.session.deletePrompt";

	/// <summary>Gives a session (<c>id</c>, or the invoking one) the display name <c>name</c>.</summary>
	public const string RenameSession = "weavie.session.rename";

	/// <summary>Opens the rename prompt for a session (<c>id</c>, or the selected one); web-handled, runs <see cref="RenameSession"/>.</summary>
	public const string RenameSessionPrompt = "weavie.session.renamePrompt";

	/// <summary>Disconnects + forgets a registered remote agent by <c>agent</c> (its name); web-handled, no Core handler.</summary>
	public const string DisconnectRemote = "weavie.session.disconnectRemote";

	/// <summary>Registers + connects a remote agent from <c>name</c>/<c>url</c>/<c>token</c>, or opens the form when none are given; web-handled.</summary>
	public const string ConnectRemote = "weavie.session.connectRemote";

	/// <summary>Registers the session command definitions into <paramref name="registry"/>.</summary>
	public static void Register(CommandRegistry registry) {
		ArgumentNullException.ThrowIfNull(registry);

		registry.Register(new CommandDefinition {
			Id = NewSession,
			SharedExecutionLane = LifecycleExecutionLane,
			LanePerSession = true,
			Scope = CommandScope.Host,
			Title = "New Session",
			RunsIn = CommandLocation.Core,
			OnTimeout = OperationSeverity.NoDeadline,
			Category = "Session",
			Description = "Create a new session on its own git worktree + branch. 'branch' is required unless 'folder' is true. 'repo' is the folder of the repository "
				+ "to create it in, any repository on this machine; omitted, it is the invoking session's repository. 'base' is 'main' (the repository's "
				+ "default branch; the default) or 'source' (the invoking session's HEAD, same repository only). Set 'existing' true to instead check out an existing branch named by 'branch' "
				+ "(no new branch; 'base' is ignored), switching to that session if one already exists. Set 'folder' true to instead open the "
				+ "session on the repository's own folder, not a worktree ('branch' is ignored, and no prompt, images or workflow is taken). An optional "
				+ "'prompt' and optional image 'attachments' are sent as the new session's first input. "
				+ "With 'workflow' (an id from listWorkflows) the new session starts that workflow instead, its first stage as the first input: "
				+ "'prompt' and 'attachments' become the run's {{run.prompt}}, 'inputs' maps each input the workflow declares to its value, and "
				+ "'roles' maps a role the workflow asks for to { model, options } of the new session's provider, saved for every workspace as it starts. "
				+ "'agentProviderId' is any provider advertised by the current host; "
				+ "omitting it uses agent.defaultProvider. 'role' is a saved role of that provider (see listWorkflows' roles) whose model and "
				+ "options the session starts on; omitting it uses that provider's default role. 'model' instead starts the session on one of "
				+ "that provider's models with no role, over its saved defaults; pass 'role' or 'model', not both. The interactive UI is the Sessions surface.",
			Aliases = ["new session", "create session", "new worktree", "branch session", "new agent", "another claude", "spin up a session", "check out branch", "open existing branch"],
			// Hidden from the palette: the human-facing entry is the Sessions surface. Still
			// reachable by Claude via listCommands/runCommand.
			ShowInPalette = false,
			ArgsSchemaJson = "{\"branch\":{\"type\":\"string\"},\"repo\":{\"type\":\"string\",\"description\":\"Path to the repository; defaults to the invoking session's\"},\"base\":{\"type\":\"string\",\"enum\":[\"source\",\"main\"]},\"existing\":{\"type\":\"boolean\"},\"resume\":{\"type\":\"boolean\",\"description\":\"With existing: reopen the conversation of the session deleted from that branch's folder\"},\"folder\":{\"type\":\"boolean\",\"description\":\"Open the repository's own folder instead of a worktree\"},\"prompt\":{\"type\":\"string\"},\"attachments\":{\"type\":\"array\",\"items\":{\"type\":\"object\",\"properties\":{\"id\":{\"type\":\"string\"},\"mime\":{\"type\":\"string\"},\"dataB64\":{\"type\":\"string\"}},\"required\":[\"id\",\"mime\",\"dataB64\"]}},\"workflow\":{\"type\":\"string\"},\"inputs\":{\"type\":\"object\"},\"roles\":{\"type\":\"object\",\"additionalProperties\":{\"type\":\"object\",\"properties\":{\"model\":{\"type\":\"string\"},\"options\":{\"type\":\"object\"}},\"required\":[\"model\"]}},\"agentProviderId\":{\"type\":\"string\",\"description\":\"Provider id advertised by the current host\"},\"role\":{\"type\":\"string\",\"description\":\"A saved role of that provider to start on; omitted starts on the default role\"},\"model\":{\"type\":\"string\",\"description\":\"A model id of that provider to start on with no role; exclusive with role\"}}",
		});

		registry.Register(new CommandDefinition {
			Id = ShowSessions,
			Title = "Sessions",
			RunsIn = CommandLocation.Web,
			Category = "Session",
			Description = "Start a new session. On mobile it also lists every session to switch to.",
			Aliases = ["new session", "show sessions"],
			DefaultKeybindings = [new CommandKeybinding { Key = "$mod+Shift+n" }],
		});

		registry.Register(new CommandDefinition {
			Id = ToggleSessionPanel,
			Title = "Session Panel",
			RunsIn = CommandLocation.Web,
			Category = "Session",
			Description = "Open the session panel: every session grouped by what needs you, with what each agent is doing.",
			Aliases = ["switch session", "go to session", "change session", "pick session", "session list"],
			// Everywhere, terminals included: the panel is the main way to find and switch sessions.
			DefaultKeybindings = [new CommandKeybinding { Key = "$mod+e" }],
		});

		registry.Register(new CommandDefinition {
			Id = PinSessionPanel,
			Title = "Pin Session Panel",
			RunsIn = CommandLocation.Web,
			Category = "Session",
			Description = "Keep the session panel docked open beside the rail, or undock it.",
			Aliases = ["dock session panel", "unpin session panel"],
		});

		registry.Register(new CommandDefinition {
			Id = ToggleParkedSessions,
			Title = "Show or Hide Parked Sessions",
			RunsIn = CommandLocation.Web,
			Category = "Session",
			Description = "Fold or unfold parked (unloaded) sessions in the rail and the session panel.",
			Aliases = ["parked sessions", "show unloaded sessions", "hide unloaded sessions", "fold parked"],
		});

		registry.Register(new CommandDefinition {
			Id = PasteNewSession,
			SharedExecutionLane = NewSessionInputExecutionLane,
			Title = "Paste Into New Session Prompt",
			RunsIn = CommandLocation.Web,
			Owner = CommandOwner.Client,
			Category = "Session",
			Description = "Paste the local clipboard into the focused new-session composer, including images.",
			Aliases = ["paste", "paste clipboard", "paste image", "paste into new session"],
			DefaultKeybindings = [new CommandKeybinding { Key = "$mod+v", When = "newSessionPromptFocused && !browserShell" }],
			KeybindingsActiveInModal = true,
			ShowInPalette = false,
		});

		registry.Register(new CommandDefinition {
			Id = ResuggestBranch,
			SharedExecutionLane = NewSessionInputExecutionLane,
			Title = "Suggest Branch Name Again",
			RunsIn = CommandLocation.Web,
			Owner = CommandOwner.Client,
			Category = "Session",
			Description = "Re-run the new-session composer's branch suggestion against the prompt as it now reads, "
				+ "replacing the current suggested or typed name. The composer suggests once on its own; this is how "
				+ "the user asks for another.",
			Aliases = ["resuggest branch", "rename branch suggestion", "suggest branch again", "new branch name"],
			KeybindingsActiveInModal = true,
		});

		registry.Register(new CommandDefinition {
			Id = ResuggestWorkflow,
			SharedExecutionLane = NewSessionInputExecutionLane,
			Title = "Suggest Workflow Again",
			RunsIn = CommandLocation.Web,
			Owner = CommandOwner.Client,
			Category = "Session",
			Description = "Reconsider the new-session workflow using the current prompt, replacing the previous suggestion or manual selection.",
			Aliases = ["resuggest workflow", "suggest workflow again"],
			KeybindingsActiveInModal = true,
		});

		registry.Register(new CommandDefinition {
			Id = SubmitNewSession,
			SharedExecutionLane = NewSessionInputExecutionLane,
			Title = "Start New Session",
			RunsIn = CommandLocation.Web,
			Owner = CommandOwner.Client,
			Category = "Session",
			Description = "Submit the new-session composer while its prompt is focused.",
			Aliases = ["submit new session", "start new session", "create session from prompt"],
			DefaultKeybindings = [new CommandKeybinding { Key = "Shift+Enter", When = "newSessionPromptFocused" }],
			KeybindingsActiveInModal = true,
			ShowInPalette = false,
		});

		registry.Register(new CommandDefinition {
			Id = OpenPr,
			Title = "Open Pull Request…",
			RunsIn = CommandLocation.Web,
			Category = "Session",
			Description = "Open one of the repository's open pull requests as a session checked out on its head "
				+ "branch, seeding the session's agent with the PR's context.",
			Aliases = ["open pr", "open pull request", "review pr", "check out pr", "open github pr", "pull request"],
			DefaultKeybindings = [new CommandKeybinding { Key = "$mod+Shift+r" }],
		});

		registry.Register(new CommandDefinition {
			Id = OpenCurrentPr,
			Title = "Open Current Pull Request",
			RunsIn = CommandLocation.Web,
			Category = "Session",
			Description = "Open the pull request associated with the active branch in the system browser.",
			Aliases = ["open current pr", "view pull request", "open branch pr"],
			DefaultKeybindings = [new CommandKeybinding { Key = "$mod+Shift+g", When = "pullRequestAvailable" }],
			When = "pullRequestAvailable",
		});

		registry.Register(new CommandDefinition {
			Id = ForkSession,
			SharedExecutionLane = LifecycleExecutionLane,
			LanePerSession = true,
			Title = "Fork Session",
			RunsIn = CommandLocation.Core,
			OnTimeout = OperationSeverity.NoDeadline,
			Category = "Session",
			Description = "Fork the invoking session into a new worktree branched off its HEAD, carrying a handoff "
				+ "brief to the new session's agent. 'branch' is required. 'handoff' is the "
				+ "summary/instruction seeded as the fork's first message.",
			Aliases = ["fork session", "branch this", "spin off", "fork this conversation", "branch off here", "try this in a branch"],
			ArgsSchemaJson = "{\"branch\":{\"type\":\"string\"},\"handoff\":{\"type\":\"string\"}}",
		});

		registry.Register(new CommandDefinition {
			Id = NextSession,
			Title = "Next Session",
			RunsIn = CommandLocation.Web,
			Category = "Session",
			Description = "Switch to the next session on the rail (wraps around).",
			Aliases = ["next session", "switch to next session"],
			When = "sessionStepAvailable",
			// ctrl+Tab cycles sessions, unguarded: the editor's editorFocused next-tab binding is the narrower
			// claim on the chord, so it takes the key while the editor holds focus and hands it back here when
			// it has no tab to step to. Literal ctrl (not $mod): Cmd+Tab is the OS app switcher.
			DefaultKeybindings = [new CommandKeybinding { Key = "ctrl+Tab", When = "" }],
		});

		registry.Register(new CommandDefinition {
			Id = PrevSession,
			Title = "Previous Session",
			RunsIn = CommandLocation.Web,
			Category = "Session",
			Description = "Switch to the previous session on the rail (wraps around).",
			Aliases = ["previous session", "prev session", "switch to previous session"],
			When = "sessionStepAvailable",
			// Mirror of NextSession: ctrl+Shift+Tab cycles backward, behind the editor's prev-tab binding.
			DefaultKeybindings = [new CommandKeybinding { Key = "ctrl+Shift+Tab", When = "" }],
		});

		registry.Register(new CommandDefinition {
			Id = FocusSession,
			Title = "Focus Session",
			RunsIn = CommandLocation.Web,
			Category = "Session",
			Description = "Bring a specific session to the foreground by 'id' (its rail slot id), optionally "
				+ "naming the 'backendId' it lives on for a session on a connected remote backend. The "
				+ "optional 'incarnation' rejects a stale activation after a slot is reused. The "
				+ "programmatic counterpart of the Sessions surface — notification click-through uses it; humans "
				+ "pick from Sessions instead.",
			Aliases = ["focus session", "bring session to front", "go to session by id"],
			// Target-specific (which session) with no meaningful no-arg palette row; the human entry is Sessions.
			ShowInPalette = false,
			ArgsSchemaJson = "{\"id\":{\"type\":\"string\",\"description\":\"Session id (rail slot id) to focus\"},"
				+ "\"backendId\":{\"type\":\"string\",\"description\":\"Backend the session lives on; omit for the page-serving backend\"},"
				+ "\"incarnation\":{\"type\":\"string\",\"description\":\"Exact live session incarnation; stale values are declined\"}}",
		});

		registry.Register(new CommandDefinition {
			Id = SelectSessionByIndex,
			Title = "Switch to Session by Number",
			RunsIn = CommandLocation.Web,
			Category = "Session",
			Description = "Switch to the Nth session on the rail (1-based, in rail order).",
			Aliases = ["switch to session", "select session", "go to session number"],
			// Literal ctrl (not $mod) to stay Ctrl on macOS, where Cmd+Shift+3/4/5 are screenshot shortcuts.
			DefaultKeybindings = CoreCommands.IndexedKeybindings("ctrl+Shift"),
			ShowInPalette = false,
			ArgsSchemaJson = "{\"index\":{\"type\":\"integer\",\"minimum\":1,\"description\":\"1-based session number in rail order\"}}",
		});

		registry.Register(new CommandDefinition {
			Id = LoadSession,
			SharedExecutionLane = LifecycleExecutionLane,
			LanePerSession = true,
			Scope = CommandScope.Host,
			Title = "Load Session",
			RunsIn = CommandLocation.Core,
			OnTimeout = OperationSeverity.ActionFailed,
			Category = "Session",
			Description = "Load a dormant session's backend (agent / terminals / LSP) in the background, by 'id', "
				+ "WITHOUT switching the page to it — so its agent runs and reports status while you stay where you "
				+ "are. Use Sessions to bring it to the foreground instead.",
			Aliases = ["load session", "start session", "wake session", "resume session in background"],
			// id-targeted (a specific dormant chip); loading the selected session is meaningless, so not in the palette.
			ShowInPalette = false,
			ArgsSchemaJson = "{\"id\":{\"type\":\"string\",\"description\":\"Session id to load in the background\"},\"clearCorruptReview\":{\"type\":\"boolean\",\"description\":\"Clear a corrupt saved review only with the user confirmation\"}}",
		});

		registry.Register(new CommandDefinition {
			Id = OpenHomeSession,
			SharedExecutionLane = LifecycleExecutionLane,
			Scope = CommandScope.Host,
			Title = "Open Home Folder Session",
			RunsIn = CommandLocation.Core,
			OnTimeout = OperationSeverity.ActionFailed,
			Category = "Session",
			Description = "Open the session on the workspace's home folder, the folder the window was opened on. A "
				+ "workspace starts with one; this brings it back after it was deleted, or loads it when it is dormant.",
			Aliases = ["open home session", "home folder session", "restore home session", "main checkout session"],
		});

		registry.Register(new CommandDefinition {
			Id = ForgetRepo,
			SharedExecutionLane = LifecycleExecutionLane,
			Scope = CommandScope.Host,
			Title = "Forget Repository",
			RunsIn = CommandLocation.Core,
			OnTimeout = OperationSeverity.ActionFailed,
			Category = "Session",
			Description = "Stop offering a repository in the new-session Repository list, by 'repo' (its path). The "
				+ "workspace remembers every repository it has had a session in; one that still has a session here, "
				+ "and the home folder's, can't be forgotten.",
			Aliases = ["forget repo", "remove repository from list", "forget repository"],
			// It needs the path, which only a caller that names one has.
			ShowInPalette = false,
			ArgsSchemaJson = "{\"repo\":{\"type\":\"string\",\"description\":\"Path of the repository to forget\"}}",
		});

		registry.Register(new CommandDefinition {
			Id = RenameSession,
			Scope = CommandScope.Host,
			Title = "Rename Session",
			RunsIn = CommandLocation.Core,
			OnTimeout = OperationSeverity.ActionFailed,
			Category = "Session",
			Description = "Give the invoking session, or the session named by 'id', the display name 'name'. Its git "
				+ "branch keeps its own name. An empty 'name' goes back to the branch's. The interactive UI is "
				+ "'Rename Session…' (weavie.session.renamePrompt).",
			Aliases = ["rename session", "name session"],
			// The human-facing entry is the prompt (RenameSessionPrompt), which collects the name.
			ShowInPalette = false,
			ArgsSchemaJson = """{"id":{"type":"string","description":"Session id to rename; omit for the invoking session"},"name":{"type":"string","description":"The new name; empty to go by the branch again"}}""",
		});

		registry.Register(new CommandDefinition {
			Id = RenameSessionPrompt,
			Title = "Rename Session…",
			RunsIn = CommandLocation.Web,
			Category = "Session",
			Description = "Ask for a session's ('id', or the selected session) display name. The interactive counterpart "
				+ "of weavie.session.rename.",
			Aliases = ["rename session", "name session", "change session title"],
			ArgsSchemaJson = """{"id":{"type":"string","description":"Session to rename; omit for the selected session"}}""",
		});

		registry.Register(new CommandDefinition {
			Id = UnloadSession,
			SharedExecutionLane = LifecycleExecutionLane,
			LanePerSession = true,
			Scope = CommandScope.Host,
			Title = "Unload Session",
			RunsIn = CommandLocation.Core,
			OnTimeout = OperationSeverity.NoDeadline,
			Category = "Session",
			Description = "Unload the invoking session, or the session named by 'id', into a dormant chip: tear its live "
				+ "backend (agent / terminals / LSP) down but keep its worktree on disk so it can be reloaded later. "
				+ "Dormant chips sort to the bottom of the rail and are skipped when cycling. To remove the worktree "
				+ "entirely, use Delete Session.",
			Aliases = ["unload session", "park session", "make session dormant", "suspend session"],
			ArgsSchemaJson = "{\"id\":{\"type\":\"string\",\"description\":\"Session id to unload; omit for the invoking session\"},"
				+ StopBackgroundWorkArg + ",\"pauseScripts\":{\"type\":\"boolean\",\"description\":\"Pause the session's armed "
				+ "scripts until it is loaded again; without it the command refuses and lists them\"}}",
		});

		// Outside the lifecycle lane: a delete holds it while its teardown runs, and that is one of the runs to stop.
		registry.Register(new CommandDefinition {
			Id = StopSetup,
			Scope = CommandScope.Host,
			Title = "Stop Worktree Setup",
			RunsIn = CommandLocation.Core,
			OnTimeout = OperationSeverity.ActionFailed,
			Category = "Session",
			Description = "Stop the worktree setup command running for the invoking session, or the session named by "
				+ "'id', with what it started; a program that detached itself keeps running. The worktree is left as far as setup got; "
				+ "weavie.session.runSetup runs it again. Also stops a teardown command, and the delete it belongs to "
				+ "then goes on.",
			Aliases = ["stop setup", "cancel setup", "kill setup", "setup stuck", "stop worktree cleanup"],
			ArgsSchemaJson = """{"id":{"type":"string","description":"Session whose setup to stop; omit for the invoking session"}}""",
		});

		registry.Register(new CommandDefinition {
			Id = RunSetup,
			SharedExecutionLane = LifecycleExecutionLane,
			LanePerSession = true,
			Scope = CommandScope.Host,
			Title = "Run Worktree Setup",
			RunsIn = CommandLocation.Core,
			OnTimeout = OperationSeverity.ActionFailed,
			Category = "Session",
			Description = "Run the repository's setup command (worktree.setupCommand) again in the worktree of the "
				+ "invoking session, or the session named by 'id', in the background. A new worktree runs it once by "
				+ "itself; use this after it failed, was stopped, or was changed.",
			Aliases = ["retry setup", "rerun setup", "run setup again", "set up worktree", "reinstall dependencies"],
			ArgsSchemaJson = """{"id":{"type":"string","description":"Session whose worktree to set up; omit for the invoking session"}}""",
		});

		registry.Register(new CommandDefinition {
			Id = DeleteSession,
			SharedExecutionLane = LifecycleExecutionLane,
			LanePerSession = true,
			Scope = CommandScope.Host,
			Title = "Delete Session",
			RunsIn = CommandLocation.Core,
			OnTimeout = OperationSeverity.NoDeadline,
			Category = "Session",
			Description = "Delete the invoking session, or the session named by 'id'. The git worktree it sits on is "
				+ "removed but its branch is kept, whoever created that worktree. A session on its repo's own folder (the "
				+ "workspace's home folder, or a worktree whose repository is gone) is dropped and its folder kept; "
				+ "weavie.session.openHome brings the home folder's session back. "
				+ "Refuses a locked worktree outright, and refuses a worktree "
				+ "with uncommitted changes or no branch unless 'force' is true. With "
				+ "'classify' true it deletes nothing and instead returns the worktree's state "
				+ "(clean/untracked/modified, or kept when the folder stays) "
				+ "for a confirm prompt. This is the programmatic entry (for agents); the interactive UI uses "
				+ "'Delete Session…' (weavie.session.deletePrompt). Every delete is recorded with who made it and why; "
				+ "listSessions with includeDeleted lists them.",
			Aliases = ["delete session", "remove session", "delete worktree", "remove worktree", "discard session"],
			// The human-facing entry is the guarded prompt (DeleteSessionPrompt); the raw delete stays reachable by Claude.
			ShowInPalette = false,
			ArgsSchemaJson = "{\"id\":{\"type\":\"string\",\"description\":\"Session id to delete; omit for the invoking session\"},"
				+ "\"force\":{\"type\":\"boolean\",\"description\":\"Delete even if the worktree has uncommitted changes\"},"
				+ "\"keepFolder\":{\"type\":\"boolean\",\"description\":\"Refuse unless the session's folder is kept (a 'kept' classification)\"},"
				+ "\"classify\":{\"type\":\"boolean\",\"description\":\"Don't delete; return the worktree state {state,label} for a confirm prompt\"},"
				+ "\"reason\":{\"type\":\"string\",\"description\":\"Required from an agent: why, kept with the deletion, e.g. 'PR #12 merged; the user asked to ship it'\"},"
				+ StopBackgroundWorkArg + "}",
		});

		registry.Register(new CommandDefinition {
			Id = RecreateSession,
			SharedExecutionLane = LifecycleExecutionLane,
			LanePerSession = true,
			Scope = CommandScope.Host,
			Title = "Recreate Session",
			RunsIn = CommandLocation.Core,
			OnTimeout = OperationSeverity.NoDeadline,
			Category = "Session",
			Description = "Recreate the session named by required 'id' with required 'agentProviderId'. Starts a fresh conversation, stops agent and shell work, and keeps the checkout, edits, and editor state.",
			ShowInPalette = false,
			ArgsSchemaJson = """{"id":{"type":"string"},"agentProviderId":{"type":"string"},""" + StopBackgroundWorkArg + "}",
		});

		registry.Register(new CommandDefinition {
			Id = ReloadSession,
			SharedExecutionLane = LifecycleExecutionLane,
			LanePerSession = true,
			Scope = CommandScope.Host,
			Title = "Reload Session",
			RunsIn = CommandLocation.Core,
			OnTimeout = OperationSeverity.NoDeadline,
			Category = "Session",
			Description = "Replace a session's backend, resuming its conversation and keeping unsaved edits. Stops its "
				+ "shells and any running turn. Needed when an operation left the session in a state Weavie can't trust.",
			ShowInPalette = false,
			ArgsSchemaJson = "{\"id\":{\"type\":\"string\",\"description\":\"Session id to reload\"}," + StopBackgroundWorkArg + "}",
		});

		registry.Register(new CommandDefinition {
			Id = ReloadSessionPrompt,
			Title = "Reload Session…",
			RunsIn = CommandLocation.Web,
			Category = "Session",
			Description = "Confirm and reload a session, resuming its conversation and keeping unsaved edits.",
			Aliases = ["reload session", "restart session", "reconnect session"],
			ArgsSchemaJson = """{"id":{"type":"string","description":"Session to reload; omit for the selected session"}}""",
		});

		registry.Register(new CommandDefinition {
			Id = CancelOperation,
			Scope = CommandScope.Host,
			Title = "Cancel Operation",
			RunsIn = CommandLocation.Core,
			OnTimeout = OperationSeverity.ActionFailed,
			Category = "Session",
			Description = "Cancel a running operation by id, from its still-running notice.",
			ShowInPalette = false,
			ArgsSchemaJson = "{\"id\":{\"type\":\"string\",\"description\":\"Operation id\"}}",
		});

		registry.Register(new CommandDefinition {
			Id = RecreateSessionPrompt,
			Title = "Recreate with…",
			RunsIn = CommandLocation.Web,
			Category = "Session",
			Description = "Choose an agent and confirm a fresh conversation in this session's checkout.",
			Aliases = ["change agent", "switch agent", "recreate session"],
			DefaultKeybindings = [new CommandKeybinding { Key = "$mod+Alt+Shift+r" }],
			ArgsSchemaJson = """{"id":{"type":"string","description":"Session to recreate; omit for the selected session"}}""",
		});

		registry.Register(new CommandDefinition {
			Id = DeleteSessionPrompt,
			Title = "Delete Session…",
			RunsIn = CommandLocation.Web,
			Category = "Session",
			Description = "Open the delete confirmation for a session ('id', or the selected session): it classifies the "
				+ "worktree and escalates the confirm when there are untracked files or uncommitted changes. The "
				+ "interactive counterpart of weavie.session.delete.",
			Aliases = ["delete session", "remove session", "delete worktree"],
			ArgsSchemaJson = "{\"id\":{\"type\":\"string\",\"description\":\"Session id to delete; omit for the selected session\"}}",
		});

		registry.Register(new CommandDefinition {
			Id = ConnectRemote,
			Title = "Add Remote Agent…",
			RunsIn = CommandLocation.Web,
			Owner = CommandOwner.Client,
			Category = "Session",
			Description = "Register a remote agent (a machine running the Weavie runner) on the user's device and connect "
				+ "to it, so it becomes a New Session location. Pass 'name', 'url' and 'token' together to add it directly: "
				+ "the runner is contacted first and nothing is saved when it can't be reached or rejects the token. A "
				+ "same-named agent is replaced. With no arguments it opens the form for the user to fill in, which keeps the "
				+ "token out of this conversation. The runner prints its URL and the file that holds its token at startup.",
			Aliases = ["add remote agent", "add remote backend", "connect remote", "connect runner", "add runner", "register remote agent", "new remote"],
			ArgsSchemaJson = "{\"name\":{\"type\":\"string\",\"description\":\"Display name for the agent, e.g. devbox\"},"
				+ "\"url\":{\"type\":\"string\",\"description\":\"Runner control-plane base URL, e.g. http://host:8800\"},"
				+ "\"token\":{\"type\":\"string\",\"description\":\"The runner token\"}}",
		});

		registry.Register(new CommandDefinition {
			Id = DisconnectRemote,
			Title = "Disconnect Remote Agent",
			RunsIn = CommandLocation.Web,
			Owner = CommandOwner.Client,
			Category = "Session",
			Description = "Disconnect a registered remote agent by 'agent' (its name): close its bridge, drop its "
				+ "sessions from the rail, and forget it from the device's saved agents. Local sessions are unaffected.",
			Aliases = ["disconnect remote agent", "remove remote agent", "forget remote agent", "disconnect agent", "remove agent"],
			// Names its agent, so it has no palette row.
			ShowInPalette = false,
			ArgsSchemaJson = "{\"agent\":{\"type\":\"string\",\"description\":\"Name of the registered remote agent to disconnect\"}}",
		});
	}

	/// <summary>
	/// Registers the Core-handled session commands onto <paramref name="dispatcher"/>, routing each to
	/// <paramref name="host"/>. Returns a disposable that unregisters them all.
	/// </summary>
	public static IDisposable RegisterHandlers(CommandDispatcher dispatcher, ISessionHost host) {
		ArgumentNullException.ThrowIfNull(dispatcher);
		ArgumentNullException.ThrowIfNull(host);

		var registrations = new List<IDisposable> {
			dispatcher.RegisterHandler(NewSession, (argsJson, ct) => NewSessionAsync(host, argsJson, ct)),
			dispatcher.RegisterHandler(ForkSession, (argsJson, ct) => host.ForkSessionAsync(
				new ForkSessionRequest {
					Branch = GetString(argsJson, "branch"),
					Handoff = GetString(argsJson, "handoff"),
				},
				ct)),
			dispatcher.RegisterContextualHandler(RecreateSession, (argsJson, context, ct) => host.RecreateSessionAsync(
				GetString(argsJson, "id"), GetString(argsJson, "agentProviderId"), GetBool(argsJson, "stopBackgroundWork"), context, ct)),
			dispatcher.RegisterContextualHandler(ReloadSession, (argsJson, context, ct) => host.ReloadSessionAsync(
				GetString(argsJson, "id"), GetBool(argsJson, "stopBackgroundWork"), context, ct)),
			dispatcher.RegisterHandler(CancelOperation, (argsJson, _) => host.CancelOperationAsync(GetString(argsJson, "id"))),
			dispatcher.RegisterHandler(LoadSession, (argsJson, ct) => host.LoadSessionAsync(GetString(argsJson, "id"), GetBool(argsJson, "clearCorruptReview"), ct)),
			dispatcher.RegisterHandler(OpenHomeSession, (_, ct) => host.OpenHomeSessionAsync(ct)),
			dispatcher.RegisterHandler(ForgetRepo, (argsJson, ct) => host.ForgetRepoAsync(GetString(argsJson, "repo"), ct)),
			dispatcher.RegisterHandler(RenameSession, (argsJson, ct) => host.RenameSessionAsync(GetString(argsJson, "id"), GetString(argsJson, "name"), ct)),
			dispatcher.RegisterHandler(StopSetup, (argsJson, _) => host.StopSetupAsync(GetString(argsJson, "id"))),
			dispatcher.RegisterHandler(RunSetup, (argsJson, ct) => host.RunSetupAsync(GetString(argsJson, "id"), ct)),
			dispatcher.RegisterContextualHandler(
				UnloadSession,
				(argsJson, context, ct) => host.UnloadSessionAsync(
					GetString(argsJson, "id"), GetBool(argsJson, "stopBackgroundWork"), GetBool(argsJson, "pauseScripts"), context, ct)),
			dispatcher.RegisterContextualHandler(DeleteSession, (argsJson, context, ct) => GetBool(argsJson, "classify")
				? host.ClassifyDeleteAsync(GetString(argsJson, "id"), ct)
				: host.DeleteSessionAsync(
					new SessionDeleteRequest(
						GetString(argsJson, "id"),
						DeleteConsent(GetBool(argsJson, "force"), GetBool(argsJson, "keepFolder")),
						GetBool(argsJson, "stopBackgroundWork"),
						GetString(argsJson, "reason")),
					context,
					ct)),
		};

		return new CompositeDisposable(registrations);
	}

	private static Task<CommandResult> NewSessionAsync(ISessionHost host, string? argsJson, CancellationToken ct) {
		NewSessionRequest request;
		try {
			request = ParseNewSessionRequest(argsJson);
		} catch (JsonException ex) {
			return Task.FromResult(CommandResult.Failure($"Invalid new session arguments: {ex.Message}"));
		}
		return host.NewSessionAsync(request, ct);
	}

	private static NewSessionRequest ParseNewSessionRequest(string? argsJson) {
		if (string.IsNullOrWhiteSpace(argsJson)) {
			return new NewSessionRequest();
		}

		using var doc = JsonDocument.Parse(argsJson);
		var args = doc.RootElement;
		if (args.ValueKind != JsonValueKind.Object) {
			throw new JsonException("Arguments must be a JSON object.");
		}

		return new NewSessionRequest {
			Branch = GetString(args, "branch"),
			Repo = GetString(args, "repo"),
			Base = GetString(args, "base"),
			Prompt = GetString(args, "prompt"),
			Attachments = GetAttachments(args),
			AgentProviderId = GetString(args, "agentProviderId"),
			Role = GetString(args, "role"),
			Model = GetString(args, "model"),
			Existing = GetBool(args, "existing"),
			Resume = GetBool(args, "resume"),
			Folder = GetBool(args, "folder"),
			Workflow = GetString(args, "workflow"),
			Inputs = args.TryGetProperty("inputs", out var inputs) && inputs.ValueKind != JsonValueKind.Null ? inputs.Clone() : null,
			Roles = args.TryGetProperty("roles", out var roles) && roles.ValueKind != JsonValueKind.Null ? roles.Clone() : null,
		};
	}

	private static string? GetString(JsonElement args, string name) {
		if (!args.TryGetProperty(name, out var prop)) {
			return null;
		}

		return prop.ValueKind switch {
			JsonValueKind.String => prop.GetString(),
			JsonValueKind.Null => null,
			_ => prop.GetRawText(),
		};
	}

	/// <summary>The consent a delete's <c>force</c> and <c>keepFolder</c> args give.</summary>
	public static SessionDeleteConsent DeleteConsent(bool force, bool keepFolder) =>
		keepFolder ? SessionDeleteConsent.KeepFolder : force ? SessionDeleteConsent.LoseWork : SessionDeleteConsent.Clean;

	/// <summary>Reads the flag <paramref name="name"/> of a command's args, as every entry point to a session command does.</summary>
	public static bool Flag(JsonElement? args, string name) =>
		args is { ValueKind: JsonValueKind.Object } element && GetBool(element, name);

	private static bool GetBool(JsonElement args, string name) {
		if (!args.TryGetProperty(name, out var prop)) {
			return false;
		}

		return prop.ValueKind switch {
			JsonValueKind.True => true,
			JsonValueKind.False => false,
			// Embedded Claude sends scalars as JSON strings ("true"/"1"); coerce leniently at the boundary.
			JsonValueKind.String => bool.TryParse(prop.GetString(), out bool b) ? b : prop.GetString() == "1",
			JsonValueKind.Number => prop.TryGetInt64(out long n) && n != 0,
			_ => false,
		};
	}

	private static IReadOnlyList<NewSessionAttachment> GetAttachments(JsonElement args) {
		if (!args.TryGetProperty("attachments", out var attachments)) {
			return [];
		}
		if (attachments.ValueKind != JsonValueKind.Array) {
			throw new JsonException("'attachments' must be an array.");
		}

		var parsed = new List<NewSessionAttachment>();
		foreach (var item in attachments.EnumerateArray()) {
			if (item.ValueKind != JsonValueKind.Object) {
				throw new JsonException("Every attachment must be an object.");
			}
			parsed.Add(new NewSessionAttachment {
				Id = AttachmentString(item, "id"),
				Mime = AttachmentString(item, "mime"),
				DataB64 = AttachmentString(item, "dataB64"),
			});
		}
		return parsed;
	}

	private static string AttachmentString(JsonElement attachment, string name) {
		if (!attachment.TryGetProperty(name, out var property) || property.ValueKind != JsonValueKind.String) {
			throw new JsonException($"Attachment '{name}' must be a string.");
		}
		return property.GetString()!;
	}

	private static string? GetString(string? argsJson, string name) {
		if (string.IsNullOrWhiteSpace(argsJson)) {
			return null;
		}

		try {
			using var doc = JsonDocument.Parse(argsJson);
			if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty(name, out var prop)) {
				return null;
			}

			return prop.ValueKind switch {
				JsonValueKind.String => prop.GetString(),
				JsonValueKind.Null => null,
				_ => prop.GetRawText(),
			};
		} catch (JsonException) {
			return null;
		}
	}

	private static bool GetBool(string? argsJson, string name) {
		if (string.IsNullOrWhiteSpace(argsJson)) {
			return false;
		}

		try {
			using var doc = JsonDocument.Parse(argsJson);
			return Flag(doc.RootElement, name);
		} catch (JsonException) {
			return false;
		}
	}

	private sealed class CompositeDisposable : IDisposable {
		private readonly List<IDisposable> _items;

		public CompositeDisposable(List<IDisposable> items) {
			_items = items;
		}

		public void Dispose() {
			foreach (var item in _items) {
				item.Dispose();
			}
		}
	}
}
