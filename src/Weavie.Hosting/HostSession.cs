using System.Text.Json;
using System.Text.Json.Nodes;
using Weavie.Core;
using Weavie.Core.Agents;
using Weavie.Core.Changes;
using Weavie.Core.Commands;
using Weavie.Core.Configuration;
using Weavie.Core.Corrections;
using Weavie.Core.Editor;
using Weavie.Core.FileActivity;
using Weavie.Core.FileSystem;
using Weavie.Core.Git;
using Weavie.Core.Hooks;
using Weavie.Core.Inference;
using Weavie.Core.Layout;
using Weavie.Core.Lsp;
using Weavie.Core.Mcp;
using Weavie.Core.Review;
using Weavie.Core.Review.Chapters;
using Weavie.Core.Review.Hints;
using Weavie.Core.Revise;
using Weavie.Core.Scripts;
using Weavie.Core.Sessions;
using Weavie.Core.Theming;
using Weavie.Core.Usage;
using Weavie.Core.Workflows;
using Weavie.Core.Workspaces;
using Weavie.Hosting.Agents;
using Weavie.Hosting.Messaging;
using Weavie.Scripts;
using Weavie.Workflows;

namespace Weavie.Hosting;

/// <summary>
/// One Weavie session: the live, workspace-scoped backend an embedded agent works in — its two PTY terminals
/// (agent + shell), provider MCP integration, the LSP bridge, the file opener, and the Monaco diff
/// presenter, all rooted at a cwd given by constructor — so a worktree session is just one rooted at a different
/// path. Platform-agnostic: it talks to the page through <see cref="IWebTransportHub"/> and spawns its PTYs through an
/// injected <see cref="IPtyLauncher"/>; a <c>HostCore</c> owns a set of exact-addressed session buses.
/// </summary>
public sealed partial class HostSession : IAsyncDisposable {

	/// <summary>Test seam for the device this session belongs to.</summary>
	internal IDevice DeviceForTest { get; }

	/// <summary>The session's capability registry.</summary>
	internal CapabilityRegistryHost Registry { get; }
	private readonly AgentConsultation _consultation;
	private readonly IFileSystem _fileSystem;
	private readonly SettingsStore _settings;

	private readonly SessionEndpoint _endpoint;
	private readonly Func<string> _label;
	private readonly MessageFeatureChannel _editorMessages;
	private readonly MessageFeatureChannel _notificationMessages;
	private readonly Lock _disposeGate = new();
	private Task? _disposeTask;
	private PullRequestStatusMonitor? _pullRequestStatus;
	private PullRequestComments? _pullRequestComments;
	private PullRequestOverview? _pullRequestOverview;
	private CoalescedSnapshotMonitor<GitStatusSnapshot>? _gitStatus;
	private CoalescedSnapshotMonitor<ReviewCommitsSnapshot>? _reviewCommits;
	private CoalescedSnapshotMonitor<ReviewHeadSnapshot>? _reviewHead;
	private CoalescedSnapshotMonitor<PullRequestSyncSnapshot>? _pullRequestSync;
	private ReviewBaseSnapshot? _reviewBase;

	/// <summary>Which watcher batches the open git review couldn't account for, and whether a listing covered them.</summary>
	internal ReviewListing ReviewListing { get; } = new();
	private string? _workspaceFailure;
	private string? _observedPathsFailure;
	private int _workspaceRootVanished;
	private int _ignoreCheckFailed;
	private string? _workspaceRootGoneCause;
	// The server catalog advertised to the page (ids + language ids + default settings) — identical for every
	// session, so serialized once; LspConfigJson adds the per-session worktree root.
	private static readonly string LspServersCatalogJson = JsonSerializer.Serialize(
		[.. LanguageServerCatalog.All.Select(d => new LspServerWire(
			d.Id,
			d.LanguageIds,
			string.IsNullOrEmpty(d.DefaultSettingsJson) ? null : JsonNode.Parse(d.DefaultSettingsJson)))],
		WireJson.Default.LspServerWireArray);

	/// <summary>
	/// Builds and starts the session's backend rooted at <paramref name="paths"/>' workspace root: its
	/// <paramref name="shellTerminals"/>, the IDE-MCP + registry servers, and the LSP multiplexer.
	/// <paramref name="endpoint"/> is this session's exact message-bus incarnation.
	/// </summary>
	internal HostSession(
		SessionEndpoint endpoint,
		IAgentProvider agentProvider,
		IReadOnlyList<string> shellTerminals,
		SessionPaths paths,
		SessionServices services,
		SessionOwner owner) {
		ArgumentNullException.ThrowIfNull(endpoint);
		ArgumentNullException.ThrowIfNull(agentProvider);
		ArgumentNullException.ThrowIfNull(shellTerminals);
		ArgumentNullException.ThrowIfNull(paths);
		ArgumentNullException.ThrowIfNull(services);
		ArgumentNullException.ThrowIfNull(owner);
		DeviceForTest = owner.Device;
		var settings = services.Settings;
		string workspaceRoot = paths.WorkspaceRoot;

		var fileSystem = new LocalFileSystem();
		var savedReview = new SavedReview(workspaceRoot);
		string reviewDirectory = savedReview.DirectoryPath;
		SecureFile.CreateDirectory(reviewDirectory);
		// state.db held the superseded uncompacted format, hundreds of MB for large generated files; it cannot load.
		File.Delete(Path.Combine(reviewDirectory, "state.db"));

		_endpoint = endpoint;
		_consultation = services.AgentConsultation;
		_fileSystem = fileSystem;
		_settings = settings;
		ModelUsage = services.AcpSessions.AttachUsage(SlotId, workspaceRoot, services.Time, agentProvider.Info.Capabilities.HasFlag(AgentProviderCapabilities.StructuredPane), owner.PreviouslyActive);
		Background = new SessionTaskScope(Tagged("[session]"), ModelUsage);
		State = new SessionState(Bus);
		WorkspaceRoot = workspaceRoot;
		Repo = paths.Repo;
		_editorMessages = Bus.Feature("editor");
		_notificationMessages = Bus.Feature("notifications");

		Peers = owner.Peers;
		_label = owner.Label;
		// Per-session command dispatcher over the app-global catalog: runCommand (MCP) and this bus's
		// commands.invoke requests both route here. Core wires the WebInvoker + Core handlers once the session exists.
		Commands = new CommandDispatcher(services.CommandRegistry);

		FileSystem = fileSystem;
		Inventory = new WorkspaceInventory(workspaceRoot);
		FileActivity = new SessionFileActivity(Inventory, Tagged("[files]"), watcherDebounceMs: 250);
		try {
			Changes = new SessionChangeTracker(fileSystem, FileActivity, workspaceRoot,
				path => PathBoundary.Contains(workspaceRoot, path) || PathBoundary.Contains(paths.ScratchDir, path),
				new IgnoredPathCache(FindIgnored, TimeProvider.System).IgnoredAmong,
				savedReview.Open());
			// Disk may have moved under a restored git review while nothing watched it, so it is listed before it is trusted.
			if (Changes.Review is not null) ReviewListing.RequireFull();
			ReviewHints = new ReviewHintStore(
				fileSystem,
				workspaceRoot,
				new ReviewPersistence(Path.Combine(reviewDirectory, "hints.db")),
				agentProvider.Info.Name,
				PublishReviewHints,
				ReportReviewHintError);
		} catch {
			FileActivity.DisposeAsync().AsTask().GetAwaiter().GetResult();
			throw;
		}
		ProjectDictionary = new(Path.Combine(workspaceRoot, ".weavie-words"), confined: true, watch: true);
		// Scratch (untitled) buffers live in a per-workspace dir outside the workspace, so they never reach the
		// file tree/index/git/agent. The file provider gets that dir as a second allowed root so the editor can
		// read/write them as ordinary working copies.
		Scratch = new ScratchStore(fileSystem, paths.ScratchDir);
		// Images pasted into the agent land here (a scratch dir outside the workspace) and their path is injected into
		// the prompt; wiped on unload so they never linger or reach the tree/git.
		PastedImages = new PastedImageStore(fileSystem, paths.PastedImagesDir);
		AgentAttachments = new AgentAttachmentStore(PastedImages);
		FileProvider = new FileProviderService(fileSystem);
		// Explicit file and directory observation follows open tabs and cached listings, never a workspace walk.
		ObservedPaths = new ObservedPathWatcher(
			fileSystem,
			FileActivity,
			ReportObservedPathsFailure,
			debounceMs: 250);
		EditorSessionChanged += _ => WatchUnlistedOpenFiles();
		Inventory.Changed += _ => WatchUnlistedOpenFiles();
		Browser = new WorkspaceBrowser(fileSystem, workspaceRoot);
		Shells = new ShellTerminalSet(
			Bus,
			settings,
			services.PtyLauncher,
			workspaceRoot,
			shellTerminals,
			paths.ShellScrollback,
			owner.AcceptTerminalInput,
			owner.ShellResized);
		FileOpener = new FileOpener(
			View.Feature("view"),
			_notificationMessages,
			FileProvider,
			workspaceRoot,
			async ct => (await FileActivity.InventorySnapshotAsync(ct).ConfigureAwait(false)).Files,
			PublishEditorFileOpen);
		DiffPresenter = new McpDiffPresenter(
			_editorMessages,
			FileProvider,
			FileOpener,
			PublishEditorClose,
			OpenEditorOverlay);
		// Tracks the editor's active file + selection (fed by the page) so the provider integration can tell
		// this session's agent what the user is looking at.
		Editor = new EditorStore();

		// Mirrors the provider's edit mode (default/acceptEdits/plan), observed off the event stream — Weavie
		// reflects it, never sets it. Drives the openDiff auto-keep + the post-turn review gating.
		ObservedMode = new ObservedPermissionMode();

		// Agent integration: start the provider-specific loopback server, render openDiff to Monaco, and expose
		// the standard registry tools to the embedded model.
		Bus.BindModelAccount(ModelUsage);
		ModelUsage.Failed += NotifyUsageFailure;
		Status = new SessionStatusMachine();
		Activity = new SessionActivityTracker(Status);
		// Appends the user's corrections (editor saves over an agent hunk, and review-UI reverts) into the
		// repo's shared ring, one entry per action — captured at the moment they act, not at a boundary.
		// See docs/specs/learn-from-corrections.md.
		Corrections = new CorrectionRecorder(Repo.Corrections);
		Changes.Corrected += edits => {
			if (settings.RequireBool(CorrectionsSettings.Enabled)) Corrections.Record(edits);
		};
		// Isolated in-place revision of a bounded region, published as in-flight on this session's bus.
		Revise = new ReviseService(services.Inference, Changes, new SessionReviseSurface(this));
		ChapterSurface = new SessionChapterSurface(this);
		Chapters = new ReviewChapterService(services.Inference, Changes, ChapterSurface, TimeProvider.System);
		Changes.ReviewChanged += Chapters.ReviewChanged;
		var eventRouter = new AgentEventRouter(Changes, ObservedMode, Status, Activity, ReviewHints);
		Events = eventRouter;
		var agentDiffPresenter = new PermissionModeDiffPresenter(DiffPresenter, ObservedMode);
		bool exposeRegistryIdeTools = agentProvider.Info.Capabilities.HasFlag(AgentProviderCapabilities.StructuredPane);
		IAgentAuthenticationTerminal authenticationTerminal = exposeRegistryIdeTools
			? new AgentAuthenticationTerminal(
				Bus.Feature("agent"),
				Bus.Feature("terminal.agent"),
				settings,
				services.PtyLauncher,
				workspaceRoot,
				paths.AuthenticationTerminalLog)
			: UnavailableAgentAuthenticationTerminal.Instance;
		WorkflowCatalog = WeavieWorkflows.Catalog(workspaceRoot);
		_workflowTurns = CreateWorkflowTurns();
		_scriptWakes = CreateScriptWakes(owner.AcceptTerminalInput);
		var scriptPort = new ScriptPort(this);
		var scriptLibrary = new ScriptLibrary(DiskScriptLibraryFiles.Instance, WeaviePaths.ScriptsDir, WeaviePaths.RepositoryScriptsDir(workspaceRoot));
		_workflowRelease = CreateWorkflowRelease();
		Workflow = CreateWorkflowRunner(fileSystem, settings, services.Workflow, agentProvider.Info, workspaceRoot);
		_workflowRail = new WorkflowRailPublisher(this);
		void ObserveRun() { if (Workflow.Current is { } run) ModelUsage.Observe(run); }
		ObserveRun();
		Workflow.Changed += ObserveRun;
		ModelUsage.Changed += PublishUsage;
		var registry = Registry = new CapabilityRegistryHost(
			AgentSessionCredential.Create(),
			agentDiffPresenter,
			[workspaceRoot],
			"weavie",
			new McpCapabilities {
				ModelAccount = ModelUsage,
				ExposeIdeTools = exposeRegistryIdeTools,
				SettingsWorkspaceRoot = Repo.Root,
				SettingsTools = services.SettingsTools,
				Device = owner.Device,
				Layout = services.Layout,
				Editor = Editor,
				Commands = Commands,
				Keybindings = services.Keybindings,
				Sessions = owner.Peers,
				Agents = services.AgentConsultation,
				Connectors = services.Connectors,
				ReviewHints = ReviewHints,
				Walkthroughs = new WalkthroughCapture(fileSystem, workspaceRoot, Changes.HasPendingAgentLines),
				Workflows = new SessionWorkflowRegistry(WorkflowCatalog, Workflow, services.Workflow.Roles, _workflowRail.PublishAsync),
				Scripts = scriptPort,
			});

		Agent = new AgentSessionHost(
			agentProvider,
			output => new AgentSessionContext {
				Output = output,
				Settings = settings,
				Workspace = workspaceRoot,
				FileSystem = fileSystem,
				Registry = registry,
				DiffPresenter = agentDiffPresenter,
				Editor = Editor,
				Runtime = services.Runtime,
				ScriptLibrary = scriptLibrary,
				Controls = owner.AgentControls,
				Events = eventRouter,
				CurrentSessionId = () => SlotId,
				AuthenticationTerminal = authenticationTerminal,
				Bindings = new AgentConversationBindings(registry, new WorkflowTurnContext(this), new WorkflowControlHold(this), Workflow.CaptureStageCall),
			},
				Bus.Feature("agent"),
				Bus.Feature("terminal.agent"),
				settings,
			services.PtyLauncher);
		AgentControls = owner.AgentControls;
		_agentDefaults = services.AgentDefaults;
		_roles = services.Workflow.Roles;
		_agentProviders = services.AgentProviders;
		_agentProviderId = agentProvider.Info.Id;
		WireAgentRoles();
		Scripts = CreateScripts(scriptPort, services, registry, workspaceRoot, scriptLibrary);
		_scriptHistorySetting = settings.Subscribe(ScriptSettings.KeptRuns, _ => Scripts.ApplyRetention());
		Agent.PlansChanged += plans => UpdateAgentPlans(plans, settings.RequireBool(AgentSettings.PlanReviewAutoOpen));
		Claude = Agent.Terminal;
		// When the agent flips into an auto-apply mode (e.g. Shift+Tab to acceptEdits, clearing a pending openDiff in
		// the TUI), tear down any stale blocking openDiff — left alone it strands its review model over the editor
		// and blocks the post-turn review. Each presenter only touches its owning session.
		ObservedMode.Changed += () => {
			if (ObservedMode.AutoAppliesEdits) {
				DiffPresenter.DismissPending();
			}
		};
		// The agent pane's input stream resolves an answered permission prompt (no hook fires at approval;
		// the tool only reports back at PostToolUse — minutes later for a long build).
		if (Claude is not null) {
			Claude.InputWritten += Status.ObserveUserInput;
			Claude.SupervisorChanged += Status.ObserveSupervisor;
		}

		// LSP: language servers spawned on demand and multiplexed over the same session bus as the terminal — each
		// monaco-languageclient gets a channel that its owning session routes to server stdio. No socket/port/token of
		// its own, so language intelligence inherits the backend's transport (in-process, WebSocket, or a future
		// TLS-proxied one) and reaches remote sessions. The catalog is advertised in LspConfigJson so the page lazily
		// starts a client per language and feeds each server its defaults (e.g. gopls needs {"semanticTokens":true}).
		Lsp = new LspController(
			workspaceRoot,
			new LspServerLauncher(),
			selector => LanguageServerCatalog.Resolve(selector) is { } descriptor
				? LspSettings.Effective(descriptor, settings, Repo.Root, workspaceRoot)
				: null,
			Tagged("[lsp]"));
		Bus.PeerDisconnected += peer => _ = Background.Run(_ => Lsp.DisconnectAsync(peer));
		WireMessages(owner.InputFrozen, owner.AcceptTerminalInput);
		WireWorkflowHold();
		WireWorkflowConversations();
		WireWorkflowHandOff();
		Workflow.Activate();
	}

	/// <summary>This live backend incarnation.</summary>
	public string Incarnation => Address.Incarnation;

	/// <summary>The immutable slot and live incarnation used by the router.</summary>
	internal SessionAddress Address => _endpoint.Address;

	/// <summary>This session's view of the other sessions on the host.</summary>
	internal ISessionPeers Peers { get; }

	private void NotifyUsageFailure(string error) => Notify("error", error);
	private void PublishUsage(long revision) => Bus.Feature("agent").Publish("spend", WireJson.Default.Int64, revision);

	internal SessionUsageAccount ModelUsage { get; }
	/// <summary>The session-owned message bus.</summary>

	internal SessionMessageBus Bus => _endpoint.Bus;

	/// <summary>Starts this session's structured runtime and advertises its bus after its exact address enters
	/// the host catalog.</summary>
	internal void ActivateOwnedRuntimeAndMessages() {
		MarkRuntimeActivated();
		_endpoint.Activate();
		_ = Background.Run(RunWorkspaceObservationAsync);
		Agent.StartStructured();
		Scripts.Resume();
	}

	private async Task RunWorkspaceObservationAsync(CancellationToken ct) {
		try {
			await FileActivity.RunObservingAsync(ct).ConfigureAwait(false);
		} catch (OperationCanceledException) when (ct.IsCancellationRequested) {
			throw;
		} catch (Exception ex) {
			ReportWorkspaceObservationFailure($"Workspace file watching stopped: {ex.Message}");
			throw;
		}
	}

	/// <summary>
	/// Ends this session when its working directory no longer exists, raising <see cref="WorkspaceRootVanished"/>
	/// for the owner to act on and keeping <paramref name="failure"/> — the observer's own account of it — for the
	/// log. Returns whether the directory is missing, so an observer whose directory is still there speaks as usual.
	/// </summary>
	internal bool EndIfWorkspaceRootIsGone(string failure) {
		if (Directory.Exists(WorkspaceRoot)) {
			return false;
		}

		if (Interlocked.Exchange(ref _workspaceRootVanished, 1) == 0) {
			Volatile.Write(ref _workspaceRootGoneCause, failure);
			WorkspaceRootVanished?.Invoke();
		}

		return true;
	}

	/// <summary>Re-arms detection after a close that did not happen: the directory came back, or the close failed.</summary>
	internal void ResumeWorkspaceRootWatch() => Interlocked.Exchange(ref _workspaceRootVanished, 0);

	/// <summary>What the observer that first found the working directory missing was reporting.</summary>
	internal string WorkspaceRootGoneCause => Volatile.Read(ref _workspaceRootGoneCause) ?? string.Empty;

	/// <summary>Raised once when this session's working directory is deleted out from under it.</summary>
	internal event Action? WorkspaceRootVanished;

	/// <summary>Reports that this session's working directory itself is gone — the one workspace failure that
	/// survives <see cref="EndIfWorkspaceRootIsGone"/>, because it is what that method found.</summary>
	internal void ReportWorkspaceRootGone(string message) => PublishCondition(ref _workspaceFailure, message);

	// An observer that fails because its directory vanished has nothing to say: the session is ending instead.
	private void ReportWorkspaceObservationFailure(string message) {
		if (!EndIfWorkspaceRootIsGone(message)) {
			PublishCondition(ref _workspaceFailure, message);
		}
	}

	// Workspace failures remain visible across reconnect: each stays true until the user acts on it.
	private void PublishCondition(ref string? condition, string message) {
		Volatile.Write(ref condition, message);
		_notificationMessages.Publish("show", WireJson.Default.ToastMessage, ToastMessage.Plain("error", message));
	}

	internal void ReplayWorkspaceFailures(MessageTarget target) {
		foreach (string? message in new[] {
			Volatile.Read(ref _workspaceFailure),
			Volatile.Read(ref _observedPathsFailure),
		}) {
			if (message is not null) {
				target.Feature("notifications").Publish("show", WireJson.Default.ToastMessage, ToastMessage.Plain("error", message));
			}
		}
	}

	/// <summary>The transient page presentation currently attached to this exact session.</summary>
	public SessionView View => _endpoint.View;

	/// <summary>Background work cancelled and drained with this session.</summary>
	internal SessionTaskScope Background { get; }

	internal PullRequestStatusMonitor PullRequestStatus =>
		_pullRequestStatus ?? throw new InvalidOperationException("Pull request status was not attached.");

	internal PullRequestComments PullRequestComments =>
		_pullRequestComments ?? throw new InvalidOperationException("Pull request comments were not attached.");

	internal PullRequestOverview PullRequestOverview =>
		_pullRequestOverview ?? throw new InvalidOperationException("Pull request overview was not attached.");

	internal CoalescedSnapshotMonitor<PullRequestSyncSnapshot> PullRequestSync =>
		_pullRequestSync ?? throw new InvalidOperationException("Pull request sync was not attached.");

	/// <summary>The last fetch of the branch a review here compares with, or null before the first.</summary>
	internal ReviewBaseSnapshot? ReviewBase {
		get => Volatile.Read(ref _reviewBase);
		set => Volatile.Write(ref _reviewBase, value);
	}

	/// <summary>Records how <paramref name="fetching"/> ended, unless a later fetch took its place.</summary>
	internal bool FinishReviewBase(ReviewBaseSnapshot fetching, ReviewBaseSnapshot finished) =>
		ReferenceEquals(Interlocked.CompareExchange(ref _reviewBase, finished, fetching), fetching);

	internal CoalescedSnapshotMonitor<GitStatusSnapshot> GitStatus =>
		_gitStatus ?? throw new InvalidOperationException("Git status was not attached.");

	internal CoalescedSnapshotMonitor<ReviewCommitsSnapshot> ReviewCommits =>
		_reviewCommits ?? throw new InvalidOperationException("Review commits were not attached.");

	internal CoalescedSnapshotMonitor<ReviewHeadSnapshot> ReviewHead =>
		_reviewHead ?? throw new InvalidOperationException("Review head was not attached.");

	internal void AttachReviewHead(CoalescedSnapshotMonitor<ReviewHeadSnapshot> monitor) {
		ArgumentNullException.ThrowIfNull(monitor);
		if (Interlocked.CompareExchange(ref _reviewHead, monitor, null) is not null) {
			throw new InvalidOperationException("Review head is already attached.");
		}
	}

	internal void AttachReviewCommits(CoalescedSnapshotMonitor<ReviewCommitsSnapshot> monitor) {
		ArgumentNullException.ThrowIfNull(monitor);
		if (Interlocked.CompareExchange(ref _reviewCommits, monitor, null) is not null) {
			throw new InvalidOperationException("Review commits are already attached.");
		}
	}

	internal void AttachGitStatus(CoalescedSnapshotMonitor<GitStatusSnapshot> monitor) {
		ArgumentNullException.ThrowIfNull(monitor);
		if (Interlocked.CompareExchange(ref _gitStatus, monitor, null) is not null) {
			throw new InvalidOperationException("Git status is already attached.");
		}
	}

	internal void AttachPullRequestSync(CoalescedSnapshotMonitor<PullRequestSyncSnapshot> monitor) {
		ArgumentNullException.ThrowIfNull(monitor);
		if (Interlocked.CompareExchange(ref _pullRequestSync, monitor, null) is not null) {
			throw new InvalidOperationException("Pull request sync is already attached.");
		}
	}

	internal void AttachPullRequestStatus(PullRequestStatusMonitor monitor, PullRequestComments comments, PullRequestOverview overview) {
		ArgumentNullException.ThrowIfNull(monitor);
		ArgumentNullException.ThrowIfNull(comments);
		ArgumentNullException.ThrowIfNull(overview);
		if (Interlocked.CompareExchange(ref _pullRequestComments, comments, null) is not null
			|| Interlocked.CompareExchange(ref _pullRequestOverview, overview, null) is not null
			|| Interlocked.CompareExchange(ref _pullRequestStatus, monitor, null) is not null) {
			throw new InvalidOperationException("Pull request status is already attached.");
		}
	}

	internal SessionState State { get; }

	/// <summary>The directory this session's agent, shell, file opener, and LSP are rooted at.</summary>
	public string WorkspaceRoot { get; }

	/// <summary>The repo this session's checkout belongs to.</summary>
	public Repo Repo { get; }

	/// <summary>The session's filesystem, used to persist the editor's autosaved buffers to disk.</summary>
	public IFileSystem FileSystem { get; }

	/// <summary>The owning worktree's shareable spelling dictionary.</summary>
	public Weavie.Core.Spelling.SpellDictionary ProjectDictionary { get; }

	/// <summary>Serves the editor's host-backed <c>file://</c> provider through this session's files feature.</summary>
	public FileProviderService FileProvider { get; }

	/// <summary>Orders this session's completed file activity and owned workspace invalidations.</summary>
	public SessionFileActivity FileActivity { get; }

	/// <summary>Observes this session's open files the workspace watcher does not report, and cached directory listings.</summary>
	public ObservedPathWatcher ObservedPaths { get; }

	/// <summary>Owns this workspace's scratch (untitled-buffer) directory; New File creates a file here.</summary>
	public ScratchStore Scratch { get; }

	/// <summary>Owns this session's pasted-image directory; an image pasted into the agent is written here and its path injected into the prompt.</summary>
	public PastedImageStore PastedImages { get; }

	/// <summary>Stages structured-agent attachments until an exact turn submission claims them.</summary>
	internal AgentAttachmentStore AgentAttachments { get; }

	/// <summary>Lists directories under the session root for the contextual file browser.</summary>
	public WorkspaceBrowser Browser { get; }

	/// <summary>The session's authoritative file and directory inventory.</summary>
	public WorkspaceInventory Inventory { get; }

	/// <summary>The selected provider's terminal-compatible agent pane, when it has one.</summary>
	public TerminalController? Claude { get; }

	/// <summary>The selected provider session and its compatibility terminal.</summary>
	public AgentSessionHost Agent { get; }

	/// <summary>The session's ordered shell terminal tabs.</summary>
	internal ShellTerminalSet Shells { get; }

	/// <summary>Resolves a clicked <c>file:line</c> and pushes its contents to the editor.</summary>
	public FileOpener FileOpener { get; }

	/// <summary>Renders agent <c>openDiff</c> proposals to the Monaco diff view and resolves them.</summary>
	public McpDiffPresenter DiffPresenter { get; }

	/// <summary>Routes command invocations from MCP or this session's bus to Core/web handlers.</summary>
	public CommandDispatcher Commands { get; }

	/// <summary>Tracks the editor's active file + selection so the agent knows what the user is looking at.</summary>
	public EditorStore Editor { get; }

	// The workspace watcher reports only the files its inventory lists, so every other open file (outside the
	// workspace, or ignored) is observed here. Scratch buffers are Weavie's own: their saves would echo back.
	private void WatchUnlistedOpenFiles() {
		lock (_editorSessionGate) {
			ObservedPaths.Watch([.. _editorSession.Open
				.Where(entry => entry.IsFile && !entry.Scratch && !WorkspaceWatcherReports(entry.Path))
				.Select(entry => entry.Path)]);
		}
	}

	// Until the first listing, every workspace file counts as listed: observing them all would cost a native watcher.
	private bool WorkspaceWatcherReports(string path) =>
		PathBoundary.Contains(WorkspaceRoot, path) && (Inventory.LastSnapshot is null || Inventory.Lists(path));

	private void ReportObservedPathsFailure(string message) {
		if (!EndIfWorkspaceRootIsGone(message)) {
			PublishCondition(ref _observedPathsFailure, message);
		}
	}

	// Runs inside agent hook handling: a git failure keeps tracking the edit and tells the user once, rather than
	// aborting the event for every other consumer.
	private IReadOnlySet<string> FindIgnored(IReadOnlyList<string> paths) {
		try {
			return new GitService().FindIgnoredAsync(WorkspaceRoot, paths).GetAwaiter().GetResult();
		} catch (GitException ex) {
			if (Interlocked.Exchange(ref _ignoreCheckFailed, 1) == 0)
				Notify("error", $"Couldn't check .gitignore for agent edits, so ignored files may appear in review: {ex.Message}");
			return new HashSet<string>();
		}
	}

	/// <summary>Records every file changed this session (diff vs. each file's session baseline).</summary>
	public SessionChangeTracker Changes { get; }

	/// <summary>Appends the user's corrections (editor saves over an agent hunk, and reverts) into the workspace's shared ring.</summary>
	public CorrectionRecorder Corrections { get; }

	/// <summary>Runs this session's in-place revisions against its own agent and worktree.</summary>
	public ReviseService Revise { get; }

	/// <summary>Where this session's review order and chapters reach its pages.</summary>
	internal SessionChapterSurface ChapterSurface { get; }

	/// <summary>Makes and places this session's review chapters on its own agent. See docs/specs/review-chapters.md.</summary>
	public ReviewChapterService Chapters { get; }

	/// <summary>The event sink provider integrations feed — the router fanning to tracker/mode/status.</summary>
	public IAgentEventSink Events { get; }

	/// <summary>The agent's edit mode (default/acceptEdits/plan), observed off provider events; Weavie reflects it, never sets it.</summary>
	public ObservedPermissionMode ObservedMode { get; }

	/// <summary>The live status of this session's agent (Starting/Working/NeedsInput/Idle/Error), for the rail.</summary>
	public SessionStatusMachine Status { get; }

	/// <summary>The one-line description of what this session's agent is doing, for the session switcher.</summary>
	public SessionActivityTracker Activity { get; }

	/// <summary>The LSP multiplexer rooted at this session's cwd, riding the web bridge.</summary>
	public LspController Lsp { get; }

	/// <summary>
	/// The rail slot this session owns.
	/// </summary>
	public string SlotId => Address.Slot;

	/// <summary>What the session is called now, used by owner-scoped notifications.</summary>
	internal string DisplayLabel => _label();

	/// <summary>
	/// The session's LSP discovery payload: its worktree root, restart revision and server catalog. Addressing
	/// belongs to the session message envelope, not the feature payload.
	/// </summary>
	public string LspConfigJson =>
		$"{{\"workspace\":\"{JsonEncodedText.Encode(WorkspaceRoot)}\",\"revision\":{LspRevision},\"servers\":{LspServersCatalogJson}}}";

	/// <summary>Counts Restart Language Servers runs; a changed value has every page restart this session's clients.</summary>
	internal int LspRevision { get; set; }

	/// <summary>
	/// Lists <paramref name="requestedPath"/> — absolute as itself, relative against the session root — for the
	/// file browser and the omnibar's open-by-path completion.
	/// </summary>
	private DirectoryListingMessage ListDirectory(MessagePeer peer, string subscriptionId, string requestedPath) {
		string path = PathIdentity.Normalize(Browser.Resolve(requestedPath));
		DirectoryWatches(peer).Watch(subscriptionId, path);
		return new(path, [.. Browser.List(path).Select(
			entry => new DirectoryEntryMessage(entry.Name, entry.Path, entry.IsDirectory))]);
	}

	/// <summary>
	/// Applies an editor <c>activeChanged</c> event from the page: updates the editor store, which pushes a
	/// <c>selection_changed</c> notification to the provider integration.
	/// </summary>
	public void UpdateActiveEditor(JsonElement message) {
		if (ActiveEditor.TryParse(message, out var editor) && editor is not null) {
			Editor.SetActive(editor);
		}
	}

	/// <summary>
	/// Applies an <c>open-editors-changed</c> message: records the full open-tab set so the IDE-MCP
	/// <c>getOpenEditors</c>/<c>close_tab</c> tools report and target the real tabs.
	/// </summary>
	public void UpdateOpenEditors(JsonElement message) =>
		Editor.SetOpenEditors(OpenEditorTab.ParseList(message));

	/// <summary>Restarts the active agent runtime when the provider supports process restart from Weavie.</summary>
	public void RestartAgent() {
		Console.WriteLine($"[session:{SlotId}] restarting agent");
		if (Claude is not null) {
			Claude.Restart();
			return;
		}

		Agent.Structured?.Restart();
	}

	/// <summary>Clears the native agent pane and starts a fresh provider conversation.</summary>
	public void StartNewAgentConversation() {
		Console.WriteLine($"[session:{SlotId}] clearing agent conversation");
		if (Agent.Structured is not { } structured) {
			throw new InvalidOperationException("This session does not use a native structured agent.");
		}
		structured.StartNewConversation();
	}

	/// <summary>Sends a prompt to the active agent using the provider's native input path.</summary>
	public void SendAgentPrompt(string text) {
		ArgumentNullException.ThrowIfNull(text);
		SendAgentInput(AgentTurnSubmission.Prompt(text));
	}

	/// <summary>Sends one atomic input to the active agent using the provider's native input path.</summary>
	private void SendAgentInput(AgentTurnSubmission input) {
		if (Claude is not null) {
			Claude.WriteAgentTurn(input.TerminalParts());
			return;
		}

		(Agent.Structured ?? throw new InvalidOperationException("This session has no agent to send input to.")).Submit(input);
	}

	/// <summary>Prefills a prompt in the active agent without submitting it, when the provider supports draft input.</summary>
	public void PrefillAgentPrompt(string text) {
		ArgumentNullException.ThrowIfNull(text);
		if (Claude is not null) {
			Claude.WriteBracketedPaste(text);
			return;
		}

		Agent.Output.Prefill(text);
	}

	/// <summary>Sends an image path to the active agent using the provider's native input path.</summary>
	public void SendAgentImagePath(string path) {
		ArgumentException.ThrowIfNullOrEmpty(path);
		if (Claude is not null) {
			Claude.WriteBracketedPaste(path);
			return;
		}

		throw new InvalidOperationException("Structured agent images must be submitted as explicit attachments.");
	}

	/// <summary>
	/// Creates a new scratch (untitled) buffer under the workspace scratch dir and opens it as a scratch tab — the
	/// host side of New File (<c>Ctrl+N</c>).
	/// </summary>
	public void OpenNewScratch() {
		string path = Scratch.CreateNew();
		FileOpener.Open(path, line: null, preview: false, scratch: true, EditorOpenIntent.Navigation);
	}

	private static Action<string> Tagged(string tag) => line => {
		Console.WriteLine($"{tag} {line}");
		Console.Out.Flush();
	};

}

internal sealed record LspServerWire(string Id, IReadOnlyList<string> LanguageIds, JsonNode? Settings);
