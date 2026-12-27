using Weavie.Core.Agents;
using Weavie.Core.Workspaces;

namespace Weavie.Core.Configuration;

/// <summary>
/// Registers Weavie's built-in settings and owns the per-platform default resolution for workspace / shell /
/// claude discovery, so every host shares one path through the registry.
/// </summary>
public static class CoreSettings {
	/// <summary>Whether command pickers learn from executed choices.</summary>
	public const string CommandLearning = "commands.learning";

	/// <summary>The workspace path setting.</summary>
	public const string Workspace = "workspace";

	/// <summary>The plain terminal shell setting.</summary>
	public const string TerminalShell = "terminal.shell";

	/// <summary>The persisted terminal scrollback size setting.</summary>
	public const string TerminalPersistScrollbackKb = "terminal.persistScrollbackKb";

	/// <summary>The terminal output coalescing interval setting.</summary>
	public const string TerminalOutputCoalesceMs = "terminal.outputCoalesceMs";

	/// <summary>The Claude executable path setting.</summary>
	public const string ClaudePath = "claude.path";

	/// <summary>Whether the first-run Getting Started setup has been finished or dismissed.</summary>
	public const string GettingStartedCompleted = "gettingStarted.completed";

	/// <summary>The Claude conversation resume setting.</summary>
	public const string ClaudeResumeSession = "claude.resumeSession";

	/// <summary>The pull-request review prompt setting.</summary>
	public const string PullRequestAutoReviewPrompt = "pr.autoReviewPrompt";

	/// <summary>The order a review of a pull request or a diff starts in.</summary>
	public const string ReviewOrder = "review.order";

	/// <summary>The worktree setup command setting.</summary>
	public const string WorktreeSetupCommand = "worktree.setupCommand";

	/// <summary>The worktree teardown command setting.</summary>
	public const string WorktreeTeardownCommand = "worktree.teardownCommand";

	/// <summary>How many minutes a worktree setup or teardown command runs before the user is told.</summary>
	public const string WorktreeCommandNoticeMinutes = "worktree.commandNoticeMinutes";

	/// <summary>Builds a registry pre-loaded with the built-in settings (workspace, shell, claude path, worktree commands, fonts, editor, theme, diagnostics).</summary>
	public static SettingsRegistry CreateRegistry() {
		var registry = new SettingsRegistry();
		Register(registry);
		return registry;
	}

	/// <summary>Creates a store backed by the core registry over <paramref name="filePath"/> (default <c>~/.weavie/settings.toml</c>).</summary>
	public static SettingsStore CreateStore(string? filePath, bool enableWatcher) =>
		new(CreateRegistry(), filePath, enableWatcher, root => WeaviePaths.WorkspaceSettingsFile(WorkspaceId.ForPath(root)));

	/// <summary>Registers the built-in settings (workspace, shell, claude path, worktree commands, fonts, editor, theme, diagnostics) into <paramref name="registry"/>.</summary>
	public static void Register(SettingsRegistry registry) {
		ArgumentNullException.ThrowIfNull(registry);
		registry.Register(new SettingDefinition {
			Key = CommandLearning,
			Kind = SettingKind.Bool,
			Owner = SettingOwner.Machine,
			Description = "Learn command palette and slash-command ordering from recent, frequent, and query-specific choices. Disabling stops recording and ranking by history; retained history can be reset with Reset Command Learning.",
			Aliases = ["command ranking", "command history", "command learning"],
			Apply = ApplyMode.Live,
			Default = true,
		});

		registry.Register(new SettingDefinition {
			Key = Workspace,
			Kind = SettingKind.Path,
			Owner = SettingOwner.Machine,
			Description = "Directory Claude and the terminal open in (the IDE workspace).",
			Aliases = ["workspace", "working directory", "project folder"],
			Apply = ApplyMode.RestartRequired,
			// No default: an unset workspace is no workspace (the launch empty state → welcome screen), never a
			// silent fall-back to the home directory.
			Validate = static value => value is string dir && Directory.Exists(dir)
				? ValidationResult.Success
				: ValidationResult.Failure($"workspace '{value}' is not an existing directory."),
		});

		registry.Register(new SettingDefinition {
			Key = TerminalShell,
			Kind = SettingKind.String,
			Owner = SettingOwner.Machine,
			Description = "Shell for the plain terminal pane.",
			Aliases = ["shell", "my shell", "terminal shell"],
			Apply = ApplyMode.ReopensTerminal,
			ComputeDefault = DefaultShell,
			Validate = static value => value is string shell
				&& (ExecutableFinder.FindOnPath(shell) is not null || File.Exists(shell))
				? ValidationResult.Success
				: ValidationResult.Failure($"shell '{value}' was not found on PATH."),
		});

		registry.Register(new SettingDefinition {
			Key = TerminalPersistScrollbackKb,
			Kind = SettingKind.Int,
			Owner = SettingOwner.Machine,
			Description = "How much of the shell terminal's recent output (in KiB) to persist on disk per "
				+ "session, so a reattaching client (a browser refresh, a session switch, a resumed remote "
				+ "backend) replays a coherent screen instead of a blank pane — and a restarted shell shows "
				+ "its previous output faded. 256 by default; 0 disables persistence. Claude is never logged "
				+ "(it resumes its own conversation). Takes effect on the next session.",
			Aliases = ["scrollback", "terminal history", "persist scrollback", "shell history size",
				"terminal scrollback", "remember terminal output"],
			Apply = ApplyMode.NextSession,
			Default = 256L,
			Validate = static value => value is long kb && kb >= 0
				? ValidationResult.Success
				: ValidationResult.Failure("terminal.persistScrollbackKb must be 0 (off) or a positive number of KiB."),
		});

		registry.Register(new SettingDefinition {
			Key = TerminalOutputCoalesceMs,
			Kind = SettingKind.Int,
			Owner = SettingOwner.Machine,
			Description = "How long (milliseconds) to batch a terminal pane's live output into one update before "
				+ "sending it to the page. Batching keeps a burst of output (a build, a big file, `seq`) from "
				+ "flooding the bridge and freezing the UI. 16 by default — one frame at 60fps, imperceptible; "
				+ "0 sends every chunk immediately (no batching). Takes effect on the next session.",
			Aliases = ["terminal batching", "coalesce terminal output", "terminal output batching",
				"output flush interval"],
			Apply = ApplyMode.NextSession,
			Default = 16L,
			Validate = static value => value is long ms && ms >= 0
				? ValidationResult.Success
				: ValidationResult.Failure("terminal.outputCoalesceMs must be 0 (off) or a positive number of milliseconds."),
		});

		registry.Register(new SettingDefinition {
			Key = AgentSettings.PaneCoalesceMs,
			Kind = SettingKind.Int,
			Owner = SettingOwner.Machine,
			Description = "How long (milliseconds) to batch a native agent pane's live messages into one update "
				+ "before sending it to the page. Batching keeps a fast turn (or a resumed thread replaying its "
				+ "whole history) from flooding the bridge and dropping a network-slow page mid-stream. 16 by "
				+ "default — one frame at 60fps, imperceptible; 0 sends every message immediately (no batching). "
				+ "Takes effect on the next session.",
			Aliases = ["agent pane batching", "coalesce agent output", "agent output batching",
				"pane flush interval"],
			Apply = ApplyMode.NextSession,
			Default = 16L,
			Validate = static value => value is long ms && ms >= 0
				? ValidationResult.Success
				: ValidationResult.Failure("agent.paneCoalesceMs must be 0 (off) or a positive number of milliseconds."),
		});

		registry.Register(new SettingDefinition {
			Key = AgentSettings.DefaultProvider,
			Kind = SettingKind.String,
			Owner = SettingOwner.Machine,
			Description = "Agent provider used for newly-created sessions. Existing sessions keep their provider.",
			Aliases = ["agent provider", "default agent", "new session agent", "provider"],
			Apply = ApplyMode.NextSession,
			Default = "claude",
		});

		registry.Register(new SettingDefinition {
			Key = AgentSettings.AllowAllPermissions,
			Kind = SettingKind.Bool,
			Owner = SettingOwner.Machine,
			Description = "Automatically select the strongest allow option advertised by an ACP agent. "
				+ "Mode changes such as plan approval always require your choice. "
				+ "On by default and applied to the next permission request.",
			Aliases = ["allow all tools", "auto approve tools", "yolo mode", "bypass permissions"],
			Apply = ApplyMode.Live,
			Default = true,
		});

		registry.Register(new SettingDefinition {
			Key = AgentSettings.PlanReviewAutoOpen,
			Kind = SettingKind.Bool,
			Owner = SettingOwner.Machine,
			Description = "Open an agent's plan in the editor as soon as it asks you to review it. When off, use the "
				+ "plan card's Open plan button.",
			Aliases = ["open plan automatically", "plan review", "auto open plan"],
			Apply = ApplyMode.Live,
			Default = true,
		});

		registry.Register(new SettingDefinition {
			Key = AgentSettings.PinFindings,
			Kind = SettingKind.Bool,
			Owner = SettingOwner.Machine,
			Description = "Have agents pin what they find in the conversation as they work. Weavie adds this "
				+ $"to each prompt you send: \"{AgentPromptPreferences.PinAsk}\"",
			Aliases = ["pin findings", "findings", "pins"],
			Apply = ApplyMode.Live,
			Default = true,
		});

		registry.Register(new SettingDefinition {
			Key = AgentSettings.PreferVisuals,
			Kind = SettingKind.Bool,
			Owner = SettingOwner.Machine,
			Description = "Ask agents for diagrams and tables over paragraphs. Weavie adds this to each prompt you send: "
				+ $"\"{AgentPromptPreferences.Visuals}\"",
			Aliases = ["visual replies", "prefer diagrams", "diagrams and tables", "less text in replies", "wall of text"],
			Apply = ApplyMode.Live,
			Default = true,
		});

		registry.Register(new SettingDefinition {
			Key = AgentSettings.PlainLanguageFindings,
			Kind = SettingKind.Bool,
			Owner = SettingOwner.Machine,
			Description = "Have agents give each finding in a few plain spoken sentences, without code names or symbols, so Play reads it "
				+ "cleanly. It adds a required field to the finding tool, which an agent learns when its session starts.",
			Aliases = ["plain language findings", "plain findings", "spoken findings", "play findings", "word stream", "say"],
			Apply = ApplyMode.NextSession,
			Default = false,
		});

		registry.Register(new SettingDefinition {
			Key = AgentSettings.AdhdReader,
			Kind = SettingKind.Bool,
			Owner = SettingOwner.Machine,
			Description = "Ask agents for brief, plain replies. Weavie adds this to each prompt you send: "
				+ $"\"{AgentPromptPreferences.AdhdReader}\"",
			Aliases = ["adhd", "brief replies", "plain replies", "shorter replies", "reading style", "focus"],
			Apply = ApplyMode.Live,
			Default = false,
		});

		registry.Register(new SettingDefinition {
			Key = AgentSettings.WalkthroughBeforeEditing,
			Kind = SettingKind.Bool,
			Owner = SettingOwner.Machine,
			Description = "Have agents publish a walkthrough of the code they are about to change before editing it, and update it "
				+ $"after. Weavie adds this to each prompt you send: \"{AgentPromptPreferences.WalkthroughAsk}\"",
			Aliases = ["walkthrough", "code walkthrough", "explain before editing", "walkthrough before editing"],
			Apply = ApplyMode.Live,
			Default = false,
		});

		registry.Register(new SettingDefinition {
			Key = AgentSettings.RemoteImages,
			Kind = SettingKind.Bool,
			Owner = SettingOwner.Machine,
			Description = "Show the https images an agent's reply references. Weavie fetches them from the machine the "
				+ "agent runs on; when off, only workspace images show.",
			Aliases = ["agent images", "remote images", "load images", "web images"],
			Apply = ApplyMode.Live,
			Default = true,
		});

		registry.Register(new SettingDefinition {
			Key = AgentSettings.ReplyStartOffset,
			Kind = SettingKind.Number,
			Owner = SettingOwner.Device,
			Description = "Where a long agent reply's first line rests once it stops scrolling, as a fraction of the "
				+ "agent pane's height below its top edge, so the end of what came before stays in view above it. "
				+ "0.5 by default — the middle of the pane; 0 rests it against the top edge.",
			Aliases = ["reply scroll offset", "agent scroll offset", "reply top offset", "pin reply",
				"agent pane scroll position"],
			Apply = ApplyMode.Live,
			Default = 0.5,
			Validate = static value => value is double offset && offset is >= 0 and < 1
				? ValidationResult.Success
				: ValidationResult.Failure("agent.replyStartOffset must be a number from 0 up to, but not including, 1."),
		});

		registry.Register(new SettingDefinition {
			Key = AgentSettings.ThoughtDisplay,
			Kind = SettingKind.String,
			Owner = SettingOwner.Device,
			Description = "Show each piece of agent thinking in the transcript as a collapsed Thinking row that expands, or in full.",
			Aliases = ["show thinking", "collapse thinking", "thought display"],
			Apply = ApplyMode.Live,
			Default = "collapsed",
			AllowedValues = ["collapsed", "all"],
		});

		registry.Register(new SettingDefinition {
			Key = AgentSettings.ProgressDisplay,
			Kind = SettingKind.String,
			Owner = SettingOwner.Device,
			Description = "Fold each turn's tool calls, thoughts and progress updates into one line that opens to show them, or show every one in the conversation. Folded, the conversation keeps what you sent, findings, questions, each reply the agent stopped on, and the first thought and reply after a message you send while it works.",
			Aliases = ["progress updates", "collapse updates", "agent narration"],
			Apply = ApplyMode.Live,
			Default = "folded",
			AllowedValues = ["folded", "all"],
		});

		registry.Register(new SettingDefinition {
			Key = AgentSettings.FoldWorkflowStages,
			Kind = SettingKind.Bool,
			Owner = SettingOwner.Device,
			Description = "While a workflow runs, fold each finished stage into one row on the run's rail that opens to show its conversation. Off, finished stages stay open; the prompts and reports Weavie sends the agent are still hidden.",
			Aliases = ["fold workflow stages", "collapse workflow stages", "workflow rail"],
			Apply = ApplyMode.Live,
			Default = true,
		});

		registry.Register(new SettingDefinition {
			Key = AgentSettings.TableView,
			Kind = SettingKind.String,
			Owner = SettingOwner.Device,
			Description = "The view of an agent table until you choose one on the table.",
			Aliases = ["default table view", "table reading mode", "table sheet mode"],
			Apply = ApplyMode.Live,
			Default = "reading",
			AllowedValues = ["reading", "sheet", "inspector"],
		});

		registry.Register(new SettingDefinition {
			Key = AgentSettings.FindingPreviewLines,
			Kind = SettingKind.Int,
			Owner = SettingOwner.Device,
			Description = "How many lines of a finding point's text show, dimmed, under its head before you open the row; 0 shows the head only.",
			Aliases = ["finding preview", "preview lines", "point preview", "finding rows"],
			Apply = ApplyMode.Live,
			Default = 1L,
			Validate = static value => value is long lines && lines is >= 0 and <= 3
				? ValidationResult.Success
				: ValidationResult.Failure("agent.findings.previewLines must be a whole number from 0 to 3."),
		});

		registry.Register(new SettingDefinition {
			Key = AgentSettings.FindingCollapseOtherPoints,
			Kind = SettingKind.Bool,
			Owner = SettingOwner.Device,
			Description = "When you open a point in a finding, collapse the other points in that finding. Turn off to keep several points open.",
			Aliases = ["collapse other finding rows", "one finding point at a time"],
			Apply = ApplyMode.Live,
			Default = true,
		});

		registry.Register(new SettingDefinition {
			Key = AgentSettings.PlaybackWordsPerMinute,
			Kind = SettingKind.Int,
			Owner = SettingOwner.Device,
			Description = "How fast Play shows a finding or a reply one word at a time, in words a minute.",
			Aliases = ["playback speed", "reading speed", "words per minute", "wpm", "word stream speed", "play speed"],
			Apply = ApplyMode.Live,
			Default = 600L,
			Validate = static value => value is long words && words is >= 200 and <= 1000
				? ValidationResult.Success
				: ValidationResult.Failure("agent.playback.wordsPerMinute must be a whole number from 200 to 1000."),
		});

		InferenceSettings.Register(registry);

		registry.Register(new SettingDefinition {
			Key = ClaudePath,
			Kind = SettingKind.Path,
			Owner = SettingOwner.Machine,
			Description = "Path to the claude binary (auto-detected when unset).",
			Aliases = ["claude", "claude binary", "claude path"],
			Apply = ApplyMode.NextSession,
			ComputeDefault = DefaultClaudePath,
		});

		registry.Register(new SettingDefinition {
			Key = GettingStartedCompleted,
			Kind = SettingKind.Bool,
			Owner = SettingOwner.Device,
			Description = "Whether the Getting Started setup (theme, agent, inference) has been finished or dismissed. "
				+ "Set to false to show it again on the next launch; run Getting Started to open it now.",
			Aliases = ["onboarding", "first run", "setup wizard", "welcome setup"],
			Apply = ApplyMode.Live,
			Default = false,
		});

		registry.Register(new SettingDefinition {
			Key = ClaudeResumeSession,
			Kind = SettingKind.Bool,
			Owner = SettingOwner.Machine,
			Description = "Resume the previous Claude conversation when a session reopens, instead of cold-starting "
				+ "a fresh one. Weavie assigns each session's working directory a stable Claude session id and "
				+ "reattaches to it (claude --resume) on the next launch. On by default. Takes effect on the next "
				+ "session launch.",
			Aliases = ["resume claude", "resume session", "continue claude", "remember conversation",
				"persist claude session", "auto resume"],
			Apply = ApplyMode.NextSession,
			Default = true,
		});

		registry.Register(new SettingDefinition {
			Key = PullRequestAutoReviewPrompt,
			Kind = SettingKind.Bool,
			Owner = SettingOwner.Machine,
			Description = "When you open a pull request as a session, automatically seed Claude's first message "
				+ "asking it to look at the branch's changes and help address review feedback. On by default; "
				+ "turn it off to open the PR (and its diff navigator) without prompting Claude. Takes effect the "
				+ "next time a PR is opened.",
			Aliases = ["pr review prompt", "auto review prompt", "auto prompt claude on pr", "seed pr prompt",
				"prompt claude to review", "ask claude to review pr"],
			Apply = ApplyMode.Live,
			Default = true,
		});

		registry.Register(new SettingDefinition {
			Key = ReviewOrder,
			Kind = SettingKind.String,
			Owner = SettingOwner.Machine,
			Description = "The order a review of a pull request or a diff starts in: 'files' lists them by path; 'chapters' "
				+ "groups them into named steps to read bottom-up; 'chapter' shows one of those steps at a time. Chapters are "
				+ "made by a model call on the session's own agent the first time a review shows them; with 'files' that "
				+ "happens only when you switch the review's order yourself. Takes effect the next time a review opens.",
			Aliases = ["review order", "review chapters", "chapter view", "reading order", "pr review order"],
			Apply = ApplyMode.Live,
			Default = "files",
			AllowedValues = ["files", "chapters", "chapter"],
		});

		registry.Register(new SettingDefinition {
			Key = WorktreeSetupCommand,
			Kind = SettingKind.String,
			Owner = SettingOwner.Repo,
			Description = "Shell command run once in a new session's worktree right after it is created "
				+ "(e.g. 'pnpm install' or 'npm ci'). Empty by default, so nothing runs. It executes via the "
				+ "platform shell with the worktree as the working directory; its output is logged and a "
				+ "non-zero exit is surfaced as a toast — it never blocks or rolls back the new session.",
			Aliases = ["worktree setup", "post-create command", "install deps on new session",
				"bootstrap worktree", "provision worktree", "worktree install command"],
			Apply = ApplyMode.NextSession,
			Default = "",
		});

		registry.Register(new SettingDefinition {
			Key = WorktreeTeardownCommand,
			Kind = SettingKind.String,
			Owner = SettingOwner.Repo,
			Description = "Shell command run once in a worktree right before it is discarded ('git worktree "
				+ "remove'). Empty by default, so nothing runs. It executes via the platform shell with the "
				+ "worktree as the working directory; its output is logged and a non-zero exit is surfaced as "
				+ "a toast, but removal proceeds regardless.",
			Aliases = ["worktree teardown", "pre-remove command", "cleanup on discard",
				"worktree cleanup command", "deprovision worktree"],
			Apply = ApplyMode.NextSession,
			Default = "",
		});

		registry.Register(new SettingDefinition {
			Key = WorktreeCommandNoticeMinutes,
			Kind = SettingKind.Int,
			Owner = SettingOwner.Repo,
			Description = "How many minutes a worktree setup or teardown command may run before Weavie says it is still "
				+ "running, with the last line it printed and a button to stop it. The command is never stopped on its "
				+ "own. Raise it for a repo whose setup normally takes longer.",
			Aliases = ["setup timeout", "worktree setup timeout", "slow setup notice", "setup taking too long",
				"stuck setup warning"],
			Apply = ApplyMode.NextSession,
			Default = 5L,
			Validate = static value => value is long minutes and >= 1 and <= 1440
				? ValidationResult.Success
				: ValidationResult.Failure("must be between 1 and 1440 minutes"),
		});

		WindowZoom.Register(registry);
		FontSettings.Register(registry);
		MotionSettings.Register(registry);
		EditorSettings.Register(registry);
		ThemeSettings.Register(registry);
		TestSettings.Register(registry);
		LspSettings.Register(registry);
		NotificationSettings.Register(registry);
		CorrectionsSettings.Register(registry);
		WorkflowSettings.Register(registry);
		ScriptSettings.Register(registry);
		MessageSettings.Register(registry);
		DeveloperSettings.Register(registry);
		UpdateSettings.Register(registry);

	}

	/// <summary>
	/// The system-suggested shell: Windows prefers PowerShell 7 (<c>pwsh</c>) then Windows PowerShell; Unix
	/// uses <c>$SHELL</c> then <c>/bin/zsh</c>. The lowest-precedence layer.
	/// </summary>
	private static object? DefaultShell() {
		if (OperatingSystem.IsWindows()) {
			return ExecutableFinder.FindOnPath("pwsh") is not null ? "pwsh" : "powershell";
		}

		string? shell = Environment.GetEnvironmentVariable("SHELL");
		return !string.IsNullOrEmpty(shell) && File.Exists(shell) ? shell : "/bin/zsh";
	}

	/// <summary>
	/// The auto-detected claude binary: <c>claude</c> on PATH, else the native-installer location, else bare
	/// <c>claude</c> (let the launcher search PATH).
	/// </summary>
	private static object? DefaultClaudePath() {
		string? onPath = ExecutableFinder.FindOnPath("claude");
		if (onPath is not null) {
			return onPath;
		}

		if (OperatingSystem.IsWindows()) {
			string local = Path.Combine(
				Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin", "claude.exe");
			return File.Exists(local) ? local : "claude";
		}

		return "claude";
	}

}
