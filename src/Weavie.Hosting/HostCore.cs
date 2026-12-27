using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Weavie.AcpDistribution;
using Weavie.Core;
using Weavie.Core.Agents;
using Weavie.Core.Commands;
using Weavie.Core.Configuration;
using Weavie.Core.Connectors;
using Weavie.Core.Corrections;
using Weavie.Core.Diagnostics;
using Weavie.Core.Editor;
using Weavie.Core.FileSystem;
using Weavie.Core.Git;
using Weavie.Core.Inference;
using Weavie.Core.Inference.Decisions;
using Weavie.Core.Layout;
using Weavie.Core.Mcp;
using Weavie.Core.Search;
using Weavie.Core.Sessions;
using Weavie.Core.Shell;
using Weavie.Core.Suggestions;
using Weavie.Core.Theming;
using Weavie.Core.Workflows;
using Weavie.Core.Workspaces;
using Weavie.Core.Worktrees;
using Weavie.Hosting.Machines;
using Weavie.Hosting.Messaging;
using Weavie.Hosting.Web;

namespace Weavie.Hosting;

/// <summary>
/// The shared, platform-agnostic host core every platform shell drives. Owns one workspace's Core graph and
/// session set, routes exact-addressed messages to their owning host/session buses, and pushes state over the bridge;
/// everything OS-specific is reached through an injected <see cref="IHostPlatform"/>. Split into three partials:
/// this file (lifecycle), <c>HostCore.WebBridge.cs</c> (message dispatch), and <c>HostCore.Sessions.cs</c>.
/// </summary>
public sealed partial class HostCore : IAsyncDisposable {
	private readonly IHostPlatform _platform;
	private readonly TimeProvider _time;
	private readonly HostRuntimeInfo _runtime;
	private readonly IWebTransportHub _bridge;
	private readonly HostMessageRouter _messages;
	private readonly MessageIngress _messageIngress;
	private readonly GlobalHostFeatures _global;
	private readonly DeferredUiQueue _menuActions;
	private readonly IDisposable _desktopUpdates;
	private MessagePeer? _applicationMenuOwner;
	private readonly string _hostIncarnation = Guid.NewGuid().ToString("n");
	private readonly IUiDispatcher _ui;
	private readonly SettingsStore _settings;
	private readonly DeviceIdentity _device;
	private readonly SettingsTools _settingsTools;
	private readonly HomeDevice _homeDevice;
	private readonly TimeSpan _operationDeadline;
	private readonly CommandRegistry _commandRegistry;
	private readonly CommandDispatcher _clientCommands;
	private readonly SuggestionRegistry _suggestionRegistry;
	private readonly KeybindingStore _keybindings;
	// App-global Claude-session-id map (keyed by cwd); each session resumes its own worktree's conversation.
	private readonly AcpSessionStore _acpSessions;
	private readonly AgentProviderRegistry _agentProviders;
	private readonly IAcpAgentCatalog _acpAgents;
	private readonly IInferenceService _inference;
	private readonly IDecisionService _decisions;
	private readonly AgentModelCatalog _agentModels;
	private readonly WorkflowRoleStore _workflowRoles;
	private readonly AgentControlDefaults _agentDefaults;
	private readonly AgentConsultation _agentConsultation;
	private readonly IConnectorCalls _connectors;
	// App-global: the machines this workspace's sessions can also run on.
	private readonly RemoteMachines _machines;
	private readonly MachineFeature _machineFeature;
	// App-global session-panel layout; same push pattern.
	private readonly RailStateStore _railState;
	// Per-workspace selected session and last-used backend, so a workspace never opens on another's; same push pattern.
	private readonly WorkspaceRailStore _workspaceRail;
	// App-global find-in-files UI state (match options, include/exclude globs, recent terms); same push pattern.
	private readonly SearchStateStore _searchState;
	private readonly Weavie.Core.Review.ReviewOverviewStateStore _reviewOverviewState;
	// App-global captured console output (stdout/stderr teed into a bounded ring), served by the in-app log viewer.
	private readonly LogBuffer _logBuffer;
	// Where a prior run's unhandled-crash report lives / rotates to; test hosts point these at a private temp
	// dir so concurrent test processes never race the real path (or each other) — see HostServices.
	private readonly string _lastCrashFile;
	private readonly string _previousCrashFile;
	private readonly string _exitJournalFile;
	// How the previous run ended when it never shut down, held from startup until a page can be told.
	private string _priorUnfinishedRun = string.Empty;
	// Lists open PRs for the Open-PR flow (GitHub by default; a static stub under the headless harness).
	private readonly Weavie.Core.Review.IPullRequestProvider _pullRequests;
	// Loads/posts a PR's review comments (same GitHub client, or the harness stub).
	private readonly Weavie.Core.Review.IReviewCommentStore _reviewComments;
	private readonly Weavie.Core.Review.IPullRequestDiscussion _pullRequestDiscussion;
	// The source system (Notion personal-access-token validate + fetch); see HostCore.Sources.cs.
	private readonly Weavie.Core.Sources.ISourceConnector _sources;
	private readonly Weavie.Core.Credentials.CredentialService _credentials;
	private readonly LayoutStore _layout;
	// Per-workspace session overlay, so reopen restores each slot's runtime and editor state.
	private readonly SessionStore _sessionStore;
	private readonly WorkflowDecisionHistory _decisionHistory;
	private readonly DeletedSessionLog _deletedSessions;
	private readonly WorkspaceFileRoutes _fileRoutes = new();
	private readonly WorkspaceHttpServer _http;
	// Every loaded or dormant session slot. Which one a page displays is client state and never appears here.
	private SessionManager? _sessions;
	private string _workspaceSessionLabel = string.Empty;
	// Empty unless the startup shell probe failed; surfaced at hello, where the user can actually see it.
	private string _environmentImportFailure = string.Empty;
	// StartAsync is idempotent: the Windows shell kicks it off early to overlap the slow WebView2 environment
	// creation, and the web launcher awaits it again — both join this one run.
	private readonly object _startGate = new();
	// Serializes catalog growth (create, fork, restore); taken before any slot's own lifecycle gate, never after.
	private readonly SemaphoreSlim _sessionCatalog = new(1, 1);
	private readonly Stopwatch _startupClock = Stopwatch.StartNew();
	private Task? _startTask;
	private Task? _disposeTask;

	// The page side of the native window (title-bar buttons, presses, chrome pushes) and the File-menu actions.
	private readonly WindowFeature _windowFeature;
	private ShellMenuController? _shellMenu;
	// The app-global stores (settings / keybindings / theme overrides) may outlive a window (Windows), so the
	// reaction handlers are kept here and detached on dispose to avoid leaking this core into them.
	private Action<IReadOnlyList<string>>? _onUnknownKeybindingCommands;
	private Action<bool>? _onKeybindingsMalformedChanged;
	private Action<SettingChange>? _onSettingChanged;
	private Action<bool>? _onSettingsMalformedChanged;
	private Action? _onCredentialsChanged;
	private Action? _onRailStateChanged;
	private Action? _onSearchStateChanged;
	private Action? _onReviewOverviewStateChanged;
	private Action? _onRecentsChanged;
	private IDisposable? _shellSettingSubscription;

	/// <summary>
	/// Builds only the cheap per-workspace stores so the shell can read the saved window
	/// geometry before creating its window; the heavy graph is built by <see cref="StartAsync"/>.
	/// </summary>
	public HostCore(
		IHostPlatform platform,
		HostServices services,
		Workspace workspace,
		WorkspaceHttpServerOptions httpOptions,
		IWorkspaceWebSocketBridge httpBridge)
		: this(platform, services, workspace, httpOptions, httpBridge, TimeProvider.System) {
	}

	internal HostCore(
		IHostPlatform platform,
		HostServices services,
		Workspace workspace,
		WorkspaceHttpServerOptions httpOptions,
		IWorkspaceWebSocketBridge httpBridge,
		TimeProvider time) {
		ArgumentNullException.ThrowIfNull(platform);
		ArgumentNullException.ThrowIfNull(services);
		ArgumentNullException.ThrowIfNull(workspace);
		ArgumentNullException.ThrowIfNull(httpOptions);
		ArgumentNullException.ThrowIfNull(httpBridge);
		ArgumentNullException.ThrowIfNull(time);
		_platform = platform;
		_time = time;
		_worktreeCommands = new WorktreeCommandRunner(time);
		ObserveWorktreeCommands();
		// The build a managed worker actually loaded (its own versions/<build>/ path), or the dev version — surfaced
		// to the embedded claude so it knows whether it's a remote worker and on which build. See HostRuntimeInfo.
		_runtime = HostRuntimeInfo.Resolve(platform.Transport, AppContext.BaseDirectory, BuildNumber);
		_bridge = platform.Bridge;
		_ui = new GuardedUiDispatcher(platform.Dispatcher, failure => {
			Log($"[ui] dispatched action failed: {failure}");
			Notify("error", $"Weavie couldn't complete an internal action: {failure.Message}",
				"ui-dispatch-failure", "View Logs", CoreCommands.ViewLogs, null);
		});
		_settings = services.Settings;
		_device = services.Device;
		_settingsTools = new SettingsTools(_settings, _device.Name);
		string settingsDirectory = Path.GetDirectoryName(_settings.FilePath)!;
		_userDictionary = new(Path.Combine(settingsDirectory, "dictionary.txt"), confined: false, watch: true);
		_userDictionary.Changed += InvalidateSpelling;
		_spellLanguages = new(settingsDirectory, _spellingHttp);
		var messagePolicy = new MessageExecutionPolicy(
			TimeSpan.FromSeconds(2),
			TimeSpan.FromSeconds(_settings.RequireInt(MessageSettings.OperationDeadlineSeconds)));
		_operationDeadline = messagePolicy.Deadline;
		_messages = new HostMessageRouter(_bridge, _ui, Log, messagePolicy, TimeProvider.System);
		_messageIngress = new MessageIngress(
			_ui,
			_messages.RouteAsync,
			_messages.Disconnect,
			_messages.Diagnostics);
		_global = new GlobalHostFeatures(_messages.Host, services, Log);
		_menuActions = new DeferredUiQueue(_ui);
		_desktopUpdates = services.DesktopUpdates.Attach(_messages.Host, RestartRisks, () => _menuActions.Enqueue(_platform.MenuActions.Quit));
		_commandRegistry = services.CommandRegistry;
		_clientCommands = new CommandDispatcher(_commandRegistry);
		_clientCommands.RegisterHandler(CoreCommands.ToggleWindow, (_, _) => {
			_ui.Post(_platform.ToggleWindow);
			return Task.FromResult(CommandResult.Success("Toggled the Weavie window."));
		});
		var themeTools = new ThemeTools(_settings, services.ThemeOverrides, _messages, _device.Name);
		_homeDevice = new HomeDevice(_settingsTools, themeTools, services.Keybindings);
		ThemeCommands.RegisterHandlers(_clientCommands, _settings, services.ThemeOverrides, themeTools, VsixPicker);
		FontCommands.RegisterHandlers(_clientCommands, _settings);
		GitBlameCommands.RegisterHandlers(_clientCommands, _settings);
		ReviewItemCommands.RegisterHandlers(_clientCommands, _settings);
		_clientCommands.RegisterHandler(CoreCommands.SpellSetLocale, (args, ct) => _spellLanguages.SetLocaleAsync(_settings, args, ct));
		_suggestionRegistry = services.SuggestionRegistry;
		_keybindings = services.Keybindings;
		_acpSessions = services.AcpSessions;
		_agentProviders = services.AgentProviders;
		_acpAgents = services.AcpAgents;
		_inference = services.Inference;
		_decisions = services.Decisions;
		_agentModels = services.AgentModels;
		_workflowRoles = services.WorkflowRoles;
		_agentDefaults = services.AgentDefaults;
		_agentConsultation = services.AgentConsultation;
		_connectors = services.Connectors;
		_machines = services.Machines;
		_railState = services.RailState;
		_searchState = services.SearchState;
		_reviewOverviewState = services.ReviewOverviewState;
		_logBuffer = services.LogBuffer;
		_lastCrashFile = services.LastCrashFile;
		_previousCrashFile = services.PreviousCrashFile;
		_exitJournalFile = services.ExitJournalFile;
		_pullRequests = services.PullRequests;
		_reviewComments = services.ReviewComments;
		_pullRequestDiscussion = services.PullRequestDiscussion;
		_sources = services.Sources;
		_credentials = services.Credentials;
		Workspace = workspace;
		_workflowDocuments = new Weavie.Core.Workflows.WorkflowDocumentFolders(WeaviePaths.WorkspaceWorkflowDocumentsDir(Id), message => _ui.Post(() => Notify("error", message)));

		// Per-workspace layout and session catalog, keyed by the folder's path id.
		_layout = LayoutPanes.CreateStore(WeaviePaths.WorkspaceLayoutFile(Id));
		_sessionStore = new SessionStore(new LocalFileSystem(), WeaviePaths.WorkspaceSessionsFile(Id));
		_sessionStore.Log += Log;
		_workspaceRail = new WorkspaceRailStore(new LocalFileSystem(), WeaviePaths.WorkspaceRailStateFile(Id));
		_workspaceRail.Log += Log;
		_commandUsage = new CommandUsageStore(new LocalFileSystem(), WeaviePaths.WorkspaceCommandUsageFile(Id));
		// Workspace-level, and every repo's suggestions read it.
		_decisionHistory = new WorkflowDecisionHistory(new LocalFileSystem(), WeaviePaths.WorkspaceDecisionHistoryFile(Id));
		_decisionHistory.Log += Log;
		_deletedSessions = new DeletedSessionLog(new LocalFileSystem(), WeaviePaths.WorkspaceDeletedSessionsFile(Id));
		_deletedSessions.Log += Log;
		_decisionHistory.Changed += EvaluateSuggestions;
		_sessionServices = CreateSessionServices(services.ScriptProcess);
		_http = new WorkspaceHttpServer(this, httpOptions, httpBridge, _fileRoutes);
		_windowFeature = new WindowFeature(_messages.Host, _platform.Window);
		_machineFeature = new MachineFeature(_messages.Host, _machines, new(
			Workspace, ReadOriginAsync, opened => _menuActions.Enqueue(() => _platform.MenuActions.OpenWorkspace(opened))));
		WireHostMessages();
		_platform.ApplicationMenu.Activated += OnApplicationMenuActivated;
		_messages.Host.PeerDisconnected += OnApplicationMenuPeerDisconnected;
	}

	/// <summary>
	/// Raised when the connection hello is built. A shell with a web-rendered title bar subscribes to push the
	/// initial native window state, which only it knows. UI thread.
	/// </summary>
	public event Action? Ready;

	/// <summary>What this host is opened on.</summary>
	public Workspace Workspace { get; }

	/// <summary>This workspace's stable identity.</summary>
	public WorkspaceId Id => Workspace.Id;

	/// <summary>The folder this workspace was opened on, a repository or a plain folder. Only a workspace on this computer has one.</summary>
	public string HomeFolder => Workspace is Workspace.Local local
		? local.Folder
		: throw new InvalidOperationException("This window's folder isn't on this computer, so its sessions can't run here.");

	/// <summary>The git <c>origin</c> the workspace is recognised by on other machines; null when it has none, or before startup has read it.</summary>
	public string? Origin { get; private set; }

	/// <summary>Whether this host already shows <paramref name="workspace"/>: the same one, or another machine's copy of its repo.</summary>
	public bool Shows(Workspace workspace) =>
		workspace.Id == Id || (workspace is Workspace.Remote remote && RepoOrigin.Same(remote.Origin, Origin));

	/// <summary>The shared HTTP origin serving this workspace's app and streamed resources.</summary>
	public string WorkspaceOrigin => _http.Origin;

	/// <summary>The authenticated workspace document served by the shared HTTP server.</summary>
	public string WorkspacePageUrl => _http.PageUrl;

	/// <summary>The native WebView document that establishes the workspace cookie before redirecting clean.</summary>
	public string WorkspaceNativePageUrl => _http.NativePageUrl;

	/// <summary>The token a browser submits once at the workspace connect page.</summary>
	public string WorkspaceAccessToken => _http.AccessToken;

	/// <summary>The saved window geometry for this workspace, or <c>null</c> when there's none (the shell centers a default).</summary>
	public WindowState? SavedWindow => _layout.Current.Window;

	/// <summary>Persists the window geometry the shell captured (size / position / maximized).</summary>
	public void SaveWindow(WindowState state) {
		ArgumentNullException.ThrowIfNull(state);
		_layout.SetWindow(state);
	}

	/// <summary>
	/// Builds the workspace's live backend: the session set (pre-existing worktrees
	/// reconciled into dormant chips), the title-bar controller, and the store reactions. Idempotent — the shell
	/// may kick it off early (to overlap WebView2 bring-up) and the web launcher awaits it again; both join one run.
	/// Call after the bridge is attached.
	/// </summary>
	public Task StartAsync() {
		lock (_startGate) {
			ObjectDisposedException.ThrowIf(_disposeTask is not null, this);
			return _startTask ??= StartCoreAsync();
		}
	}

	internal void LogStartup(string phase) =>
		_logBuffer.Append($"[startup/host] {phase} +{_startupClock.ElapsedMilliseconds}ms (workspace={Id.Value})");

	private async Task StartCoreAsync() {
		LogStartup("backend starting");
		_shellMenu = new ShellMenuController(_platform.MenuActions);
		await _http.StartAsync().ConfigureAwait(false);
		LogStartup("HTTP server ready");
		// Record any unhandled background-thread exception to a crash log (and stderr) before the runtime tears
		// down, so a hard exit leaves a trace instead of vanishing; surfaced as a toast on the next launch.
		CrashReporter.Install(line => Log($"[crash] {line}"), _lastCrashFile);
		// A crash reports itself; being stopped from outside does not, so the run also marks itself live and
		// stamps how it ends. A marker still reading "running" is the only trace such an ending leaves. A
		// runner-managed worker is exempt: its supervisor kills and restarts it by design, so an ending it never
		// stamped is routine there rather than the anomaly this reports.
		_priorUnfinishedRun = _runtime.Managed
			? string.Empty
			: ExitJournal.Start(line => Log($"[exit] {line}"), _exitJournalFile, _logBuffer.PersistentFile) ?? string.Empty;

		// Any launch context can carry a truncated environment and a stingy open-file limit — a Finder .app or
		// desktop entry via launchd, a headless host under a supervisor. Raise the descriptor limit so a second
		// session can't exhaust it mid-switch, and import the login-shell environment so spawned children (LSP
		// servers, git) resolve as from a terminal. Both no-op on Windows and when nothing needs raising.
		PosixFileLimit.RaiseToHardLimit(line => Log($"[fd] {line}"));
		_environmentImportFailure =
			await LoginShellEnvironment.ImportOnceAsync(line => Log($"[env] {line}")).ConfigureAwait(false);
		LogStartup("shell environment imported");

		_bridge.MessageReceived += OnWebMessage;
		_bridge.PeerDisconnected += OnWebPeerDisconnected;

		_sessions = new SessionManager();
		if (Workspace is Workspace.Local) {
			await OpenHomeAsync().ConfigureAwait(false);
		}

		WireReactions();
		_http.MarkReady();
		LogStartup("backend ready");
	}

	private async Task OpenHomeAsync() {
		// One git probe shared by the rail label and the worktree manager (was two redundant is-repo calls).
		var (git, isRepo) = await ProbeGitAsync().ConfigureAwait(false);
		LogStartup("Git probe finished");
		_workspaceSessionLabel = await FolderLabelAsync(git, HomeFolder, isRepo).ConfigureAwait(false);
		LogStartup("branch resolved");
		if (isRepo) {
			await ReadOriginAsync(CancellationToken.None).ConfigureAwait(false);
		}

		// Reconcile checkouts first, then restore per-slot runtime/editor state and the home folder's session.
		var home = _home = OpenRepo(HomeFolder, git, isRepo);
		_repos[home.Id] = home;
		await ReconcileWorktreesOnOpenAsync().ConfigureAwait(false);
		LogStartup("worktrees discovered");
		await GatedAsync(_sessionCatalog, RestoreSessionStateAsync, CancellationToken.None).ConfigureAwait(false);
		LogStartup("sessions restored");

		// Contextual suggestions: the manifest probe runs off the hot path; its state is pushed independently.
		home.Suggestions.Start();
	}

	/// <summary>Waits for this workspace server to be stopped (the Headless process lifetime).</summary>
	public Task WaitForShutdownAsync() => _http.WaitForShutdownAsync();

	/// <summary>
	/// The same-origin page bootstrap: the device setting groups, agent defaults, command catalog, keybindings, and
	/// shell config. Call after <see cref="StartAsync"/>.
	/// </summary>
	public string BuildBootstrap() => BuildBootstrap("./");

	private string BuildBootstrap(string address) {
		string welcome = Workspace == Workspace.None
			? WelcomeController.ConfigScript(_platform.Recents, _settings, _platform.Window.Chrome, _machines)
			: string.Empty;
		return
			$"window.__WEAVIE_ADDRESS__ = {JsonSerializer.Serialize(address, WireJson.Default.String)};"
			+ welcome
			+ _global.BootstrapScript()
			+ ShellProtocol.BuildConfigScript(_platform.ChromePlatform, _platform.Window.Chrome, Workspace.Label, _platform.Recents, BuildNumber);
	}

	internal string BuildCrossOriginBootstrap() =>
		BuildBootstrap(_http.TransportUrl);

	/// <summary>The app's build identity (public version plus internal build number, e.g. <c>0.2.1.1507</c>), stamped at build time.</summary>
	public static string BuildNumber =>
		typeof(HostCore).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
		?? throw new InvalidOperationException("Weavie.Hosting has no AssemblyInformationalVersion — the build-stamp target did not run.");

	/// <summary>Connects the initialized native workspace WebView to the device zoom setting on its UI thread.</summary>
	public void AttachPageZoom(Web.IWebSurface surface) => _windowFeature.AttachPageZoom(surface, _settings, _ui);

	/// <summary>Pushes the native window's current state for title-bar chrome and attention delivery.</summary>
	public void PushWindowState(bool maximized, bool focused) => _windowFeature.PushState(maximized, focused);

	/// <summary>
	/// Wires the live reactions to store changes: a changed shell reopens the terminal; the device setting,
	/// agent and keybinding pushes live in GlobalHostFeatures.
	/// </summary>
	private void WireReactions() {
		// A changed shell (ApplyMode.ReopensTerminal) reopens every loaded session's shell pane.
		_shellSettingSubscription = _settings.Subscribe(
			CoreSettings.TerminalShell,
			_ => _ui.Post(() => {
				foreach (var session in LoadedSessions()) {
					session.Shells.Restart();
				}
			}));

		// Broadcast marshals to the UI thread and the stores are thread-safe, so call it directly.
		_onSettingChanged = change => {
			if (change.Key == CoreSettings.CommandLearning) PushCommandUsage();
			// Getting Started just asked about inference, so don't ask again this run.
			if (change.Key == CoreSettings.GettingStartedCompleted) {
				Interlocked.Exchange(ref _automaticInferenceOffered, 1);
			}

			if (change.Key is InferenceSettings.Enabled or InferenceSettings.AllowAutomatic) {
				_messages.Host.Feature("sessionCreation").Publish("workflowCatalogChanged", WireJson.Default.EmptyPayload, EmptyPayload.Value);
				if (AutomaticInferenceEnabled()) ClearAutomaticInferenceOffer();
			}

			if (change.Key is CoreSettings.WorktreeSetupCommand or TestSettings.Profile
				or CorrectionsSettings.Enabled or CorrectionsSettings.LearnThreshold or InferenceSettings.DecisionProvider) {
				foreach (var repo in ReposAffectedBy(change)) {
					repo.Suggestions.Evaluate();
				}
			}

			if (change.Key == TestSettings.Profile) {
				foreach (var repo in ReposAffectedBy(change)) {
					PushTestProfile(repo);
				}
			}
		};
		_settings.SettingChanged += _onSettingChanged;

		// A hand-edit that breaks settings.toml is otherwise silent (the parse error only reaches the console):
		// surface it where the user is, and clear it (same toast key) once the file parses cleanly again.
		_onSettingsMalformedChanged = NotifySettingsMalformed;
		_settings.MalformedChanged += _onSettingsMalformedChanged;

		// A binding to a typo'd/unknown command id is otherwise dropped silently (console only): name it so the
		// user learns why their key does nothing.
		_onUnknownKeybindingCommands = NotifyUnknownKeybindingCommands;
		_keybindings.UnknownCommandsChanged += _onUnknownKeybindingCommands;

		// A parse error in keybindings.json keeps the last-good bindings (it no longer wipes them to defaults):
		// surface that the file is being ignored, and clear it (same toast key) once it parses cleanly again.
		_onKeybindingsMalformedChanged = NotifyKeybindingsMalformed;
		_keybindings.MalformedChanged += _onKeybindingsMalformedChanged;

		// A connect or disconnect (in any window sharing the app-global credentials) re-pushes which links open in Weavie.
		_onCredentialsChanged = PublishConnectedLinkHosts;
		_credentials.Changed += _onCredentialsChanged;

		// Session rail UI state (panel layout, and this workspace's selection and last-used backend): same re-push-on-change.
		_onRailStateChanged = PushRailStateToWeb;
		_railState.Changed += _onRailStateChanged;
		_workspaceRail.Changed += _onRailStateChanged;

		// Find-in-files UI state (options + globs + recent terms): same re-push-on-change.
		_onSearchStateChanged = PushSearchStateToWeb;
		_searchState.Changed += _onSearchStateChanged;
		_onReviewOverviewStateChanged = PushReviewOverviewStateToWeb;
		_reviewOverviewState.Changed += _onReviewOverviewStateChanged;

		// Recent workspaces are app-global: opening/pruning one in any window refreshes every existing File menu.
		_onRecentsChanged = PushRecentWorkspacesToWeb;
		_platform.RecentsChanged += _onRecentsChanged;

		// Layout: when the store changes (a reconciled web edit, or an MCP setLayout), push the canonical
		// document back so the web re-renders. Change events arrive off the UI thread.
		_layout.Changed += _ => _ui.Post(PushLayoutToWeb);

	}

	// Surfaces (or clears) the malformed-settings toast. Keyed so the "reloaded" info replaces the lingering
	// error in place once the file parses again. Called on the live transition and once during hello.
	private void NotifySettingsMalformed(bool malformed) {
		if (malformed) {
			Notify("error", $"Your settings file ({_settings.FilePath}) has errors and is being ignored until you fix it.", "settings-malformed");
		} else {
			Notify("info", "Settings reloaded — your settings.toml is active again.", "settings-malformed");
		}
	}

	// Surfaces a warning naming the keybindings.json command ids that match no command (their bindings are
	// dropped). Empty ⇒ the file is clean now: no-op (the prior warn auto-dismisses). Called on the live
	// change and once during hello.
	private void NotifyUnknownKeybindingCommands(IReadOnlyList<string> ids) {
		if (ids.Count == 0) {
			return;
		}

		string list = string.Join(", ", ids.Select(id => $"'{id}'"));
		string verb = ids.Count == 1 ? "that binding was" : "those bindings were";
		Notify("warn", $"keybindings.json references unknown command {list} — {verb} ignored.", "keybindings-unknown");
	}

	// Surfaces (or clears) the malformed-keybindings toast. Keyed so the "reloaded" info replaces the lingering
	// error in place once the file parses again. Called on the live transition and once during hello.
	private void NotifyKeybindingsMalformed(bool malformed) {
		if (malformed) {
			Notify("error", $"Your keybindings file ({_keybindings.FilePath}) has errors — your custom bindings are kept, but edits are ignored until you fix it.", "keybindings-malformed");
		} else {
			Notify("info", "Keybindings reloaded — your keybindings.json is active again.", "keybindings-malformed");
		}
	}

	private static void Log(string line) {
		Console.WriteLine(line);
		Console.Out.Flush();
	}

	/// <inheritdoc/>
	public ValueTask DisposeAsync() {
		lock (_startGate) {
			return new ValueTask(_disposeTask ??= DisposeCoreAsync(_startTask));
		}
	}

	private async Task DisposeCoreAsync(Task? startTask) {
		var failures = new List<Exception>();
		void Attempt(Action action) {
			try {
				action();
			} catch (Exception ex) {
				failures.Add(ex);
			}
		}

		async Task AttemptAsync(Func<Task> action) {
			try {
				await action().ConfigureAwait(false);
			} catch (Exception ex) {
				failures.Add(ex);
			}
		}

		if (startTask is not null) {
			await AttemptAsync(() => startTask).ConfigureAwait(false);
		}

		Attempt(() => _bridge.MessageReceived -= OnWebMessage);
		Attempt(() => _bridge.PeerDisconnected -= OnWebPeerDisconnected);
		Attempt(() => _platform.ApplicationMenu.Activated -= OnApplicationMenuActivated);
		Attempt(() => _messages.Host.PeerDisconnected -= OnApplicationMenuPeerDisconnected);
		Attempt(_platform.ApplicationMenu.Clear);
		// Before the endpoints are waited out: a delete in progress waits for its teardown.
		await AttemptAsync(() => _worktreeCommands.DisposeAsync().AsTask()).ConfigureAwait(false);
		await AttemptAsync(() => _messageIngress.DisposeAsync().AsTask()).ConfigureAwait(false);
		await AttemptAsync(() => _messages.Host.QuiesceAsync()).ConfigureAwait(false);
		await AttemptAsync(DisposeSystemNotificationsAsync).ConfigureAwait(false);
		Attempt(_desktopUpdates.Dispose);
		Attempt(_menuActions.Close);
		Attempt(DetachReactions);
		Attempt(_global.Dispose);
		Attempt(() => _drainTick?.Cancel());
		Attempt(_sessionStore.Flush);

		var sessions = _sessions;
		_sessions = null;
		if (sessions is not null) {
			await AttemptAsync(() => sessions.DisposeAsync().AsTask()).ConfigureAwait(false);
		}

		_userDictionary.Changed -= InvalidateSpelling;
		_userDictionary.Dispose();
		await AttemptAsync(() => _messages.DisposeAsync().AsTask()).ConfigureAwait(false);
		_spellLanguages.Dispose();
		_spellingHttp.Dispose();
		_agentImages.Dispose();
		await AttemptAsync(() => _http.DisposeAsync().AsTask()).ConfigureAwait(false);
		if (failures.Count > 0) {
			throw new AggregateException("One or more host shutdown operations failed.", failures);
		}
	}

	private void DetachReactions() {
		if (_onUnknownKeybindingCommands is not null) {
			_keybindings.UnknownCommandsChanged -= _onUnknownKeybindingCommands;
			_onUnknownKeybindingCommands = null;
		}

		if (_onKeybindingsMalformedChanged is not null) {
			_keybindings.MalformedChanged -= _onKeybindingsMalformedChanged;
			_onKeybindingsMalformedChanged = null;
		}

		_shellSettingSubscription?.Dispose();
		_shellSettingSubscription = null;
		_windowFeature.Dispose();
		_machineFeature.Dispose();
		if (_onSettingChanged is not null) {
			_settings.SettingChanged -= _onSettingChanged;
			_onSettingChanged = null;
		}

		if (_onSettingsMalformedChanged is not null) {
			_settings.MalformedChanged -= _onSettingsMalformedChanged;
			_onSettingsMalformedChanged = null;
		}

		if (_onCredentialsChanged is not null) {
			_credentials.Changed -= _onCredentialsChanged;
			_onCredentialsChanged = null;
		}

		if (_onRailStateChanged is not null) {
			_railState.Changed -= _onRailStateChanged;
			_onRailStateChanged = null;
		}

		if (_onSearchStateChanged is not null) {
			_searchState.Changed -= _onSearchStateChanged;
			_onSearchStateChanged = null;
		}

		if (_onReviewOverviewStateChanged is not null) {
			_reviewOverviewState.Changed -= _onReviewOverviewStateChanged;
			_onReviewOverviewStateChanged = null;
		}
		if (_onRecentsChanged is not null) {
			_platform.RecentsChanged -= _onRecentsChanged;
			_onRecentsChanged = null;
		}
	}
}

internal sealed record WindowStateChanged(bool Maximized, bool Focused);
