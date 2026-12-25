using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Data.Sqlite;
using Weavie.AgentClientProtocol;
using Weavie.Core.Agents;
using Weavie.Core.Changes;
using Weavie.Core.Commands;
using Weavie.Core.Configuration;
using Weavie.Core.Editor;
using Weavie.Core.FileSystem;
using Weavie.Core.Layout;
using Weavie.Core.Mcp;
using Weavie.Core.Review.Hints;
using Weavie.Core.Scripts;
using Weavie.Core.Sessions;
using Weavie.Core.Theming;
using Weavie.Core.Workflows;
using Weavie.Scripts;
using Weavie.Workflows;

namespace Weavie.Hosting.Tests;

internal sealed class AcpAgentSessionFixture : IAsyncDisposable {
	private readonly TempDirectory _directory;
	private readonly KeybindingStore _keybindings;
	private readonly RecordingConversationOutput _output;
	private readonly Channel<AgentControlState> _controls = Channel.CreateUnbounded<AgentControlState>();
	private readonly Channel<IReadOnlyList<AgentTurnSubmission>> _queues =
		Channel.CreateUnbounded<IReadOnlyList<AgentTurnSubmission>>();
	private readonly IAgentAuthenticationTerminal _authenticationTerminal;

	private AcpAgentSessionFixture(
		TempDirectory directory,
		SettingsStore settings,
		KeybindingStore keybindings,
		EditorStore editor,
		AcpSessionStore sessions,
		TestSessionControls controls,
		AcpAgentSession session,
		RecordingConversationOutput output,
		RecordingAgentEventSink events,
		IAgentAuthenticationTerminal authenticationTerminal,
		ReviewHintStore reviewHints,
		WorkflowRunner workflow,
		RecordingWorkflowPort workflowPort,
		TestControlHold controlHold, CapabilityRegistryHost registry) {
		_directory = directory;
		ControlHold = controlHold;
		Registry = registry;
		Workflow = workflow;
		WorkflowKickoffs = workflowPort.Kickoffs;
		ReviewHints = reviewHints;
		Settings = settings;
		_keybindings = keybindings;
		Editor = editor;
		Sessions = sessions;
		Roles = controls.Roles;
		SessionControls = controls.Session;
		Session = session;
		_output = output;
		Events = events;
		_authenticationTerminal = authenticationTerminal;
		session.ControlStateChanged += state => _controls.Writer.TryWrite(state);
		session.QueuedSubmissionsChanged += queued => _queues.Writer.TryWrite(queued);
	}

	public CapabilityRegistryHost Registry { get; }
	public AcpAgentSession Session { get; }
	public AcpSessionStore Sessions { get; }
	public void SetControlDefault(string provider, string axis, string value) {
		var snapshot = Roles.Snapshot(provider);
		var controls = new Dictionary<string, AgentControlDefault>(snapshot.Start.Controls) { [axis] = new(value, false) };
		Roles.SetStart(provider, snapshot.Revision, snapshot.DefaultRole, snapshot.Start with { Controls = controls });
	}

	public Weavie.Core.Workflows.WorkflowRoleStore Roles { get; }
	public SessionAgentControls SessionControls { get; }
	public ReviewHintStore ReviewHints { get; }
	public WorkflowRunner Workflow { get; }
	public ConcurrentQueue<WorkflowKickoff> WorkflowKickoffs { get; }
	public TestControlHold ControlHold { get; }
	public EditorStore Editor { get; }
	public RecordingAgentEventSink Events { get; }
	public required RecordingModelAccount Usage { get; init; }
	public string Workspace => _directory.Combine("workspace");
	public SettingsStore Settings { get; }
	public string FakeAcpStateDirectory => _directory.Combine("weavie", "fake-acp-state");

	/// <summary>The personal script library folder the session's instructions list.</summary>
	public string PersonalScriptsFolder => _directory.Combine("personal-scripts");
	public AgentLaunch? AuthenticationLaunch =>
		(_authenticationTerminal as RecordingAuthenticationTerminal)?.Launch;

	public IReadOnlyList<AgentPaneMessage> Messages => _output.History.ToArray();
	public IReadOnlyList<string> Prefills => _output.Prefills.ToArray();
	public IReadOnlyList<AgentBlockRecord> PublishedBlocks => _output.Blocks.ToArray();

	/// <summary>A started fixture that allows every permission and has no saved session.</summary>
	public static async Task<AcpAgentSessionFixture> StartedAsync() {
		var fixture = Create(allowAllPermissions: true, persistedSessionId: null);
		await fixture.StartAsync();
		return fixture;
	}

	public static AcpAgentSessionFixture Create(bool allowAllPermissions, string? persistedSessionId) {
		return Create(
			"fake",
			"Fake ACP",
			ExecutablePath("tools", "Weavie.FakeAcp", "weavie-fake-acp"),
			new Dictionary<string, string>(StringComparer.Ordinal),
			allowAllPermissions,
			persistedSessionId,
			failSessionPersistence: false);
	}

	/// <summary>The fake under Codex's provider id, which takes its launch model as Codex does.</summary>
	public static AcpAgentSessionFixture CreateCodex() => Create(
		"codex-acp",
		"Codex",
		ExecutablePath("tools", "Weavie.FakeAcp", "weavie-fake-acp"),
		new Dictionary<string, string>(StringComparer.Ordinal),
		allowAllPermissions: true,
		persistedSessionId: null,
		failSessionPersistence: false);

	/// <summary>The fake as Codex's adapter: it never answers background work that ends after its prompt.</summary>
	public static AcpAgentSessionFixture CreateWithoutBackgroundReports() => Create(
		"fake", "Codex-like ACP", ExecutablePath("tools", "Weavie.FakeAcp", "weavie-fake-acp"),
		new Dictionary<string, string>(StringComparer.Ordinal) { ["WEAVIE_FAKE_ACP_MODE"] = "no-background-subagents" },
		allowAllPermissions: true, persistedSessionId: null, failSessionPersistence: false);

	public static AcpAgentSessionFixture CreateWithFailingPersistence(bool allowAllPermissions) => Create(
		"fake",
		"Fake ACP",
		ExecutablePath("tools", "Weavie.FakeAcp", "weavie-fake-acp"),
		new Dictionary<string, string>(StringComparer.Ordinal),
		allowAllPermissions,
		persistedSessionId: null,
		failSessionPersistence: true);

	public static AcpAgentSessionFixture CreateMixedRequestIdAdapter() => Create(
		"fake",
		"Mixed request ID ACP",
		ExecutablePath("tools", "Weavie.FakeAcp", "weavie-fake-acp"),
		new Dictionary<string, string>(StringComparer.Ordinal) {
			["WEAVIE_FAKE_ACP_MODE"] = "mixed-request-ids",
		},
		allowAllPermissions: true,
		persistedSessionId: null,
		failSessionPersistence: false);

	public static AcpAgentSessionFixture CreateWithoutSteeringAdapter() => Create(
		"fake",
		"Non-steering ACP",
		ExecutablePath("tools", "Weavie.FakeAcp", "weavie-fake-acp"),
		new Dictionary<string, string>(StringComparer.Ordinal) {
			["WEAVIE_FAKE_ACP_MODE"] = "no-steering",
		},
		allowAllPermissions: true,
		persistedSessionId: null,
		failSessionPersistence: false);

	public static AcpAgentSessionFixture CreateWithoutImagesAdapter() => Create(
		"fake",
		"Text-only ACP",
		ExecutablePath("tools", "Weavie.FakeAcp", "weavie-fake-acp"),
		new Dictionary<string, string>(StringComparer.Ordinal) {
			["WEAVIE_FAKE_ACP_MODE"] = "no-images",
		},
		allowAllPermissions: true,
		persistedSessionId: null,
		failSessionPersistence: false);

	public static AcpAgentSessionFixture CreateImmediatelyMalformedAdapter() => Create(
		"fake",
		"Malformed ACP",
		ExecutablePath("tools", "Weavie.FakeAcp", "weavie-fake-acp"),
		new Dictionary<string, string>(StringComparer.Ordinal) {
			["WEAVIE_FAKE_ACP_MODE"] = "immediate-malformed",
		},
		allowAllPermissions: true,
		persistedSessionId: null,
		failSessionPersistence: false);

	public static AcpAgentSessionFixture CreateHeldAuthenticationAdapter() => Create(
		"fake",
		"Authentication ACP",
		ExecutablePath("tools", "Weavie.FakeAcp", "weavie-fake-acp"),
		new Dictionary<string, string>(StringComparer.Ordinal) {
			["WEAVIE_FAKE_ACP_MODE"] = "held-authentication",
		},
		allowAllPermissions: true,
		persistedSessionId: null,
		failSessionPersistence: false);

	public static AcpAgentSessionFixture CreateAgentAuthenticationAdapter() => Create(
		"fake",
		"Authentication ACP",
		ExecutablePath("tools", "Weavie.FakeAcp", "weavie-fake-acp"),
		new Dictionary<string, string>(StringComparer.Ordinal) {
			["WEAVIE_FAKE_ACP_MODE"] = "agent-authentication",
		},
		allowAllPermissions: true,
		persistedSessionId: null,
		failSessionPersistence: false);

	public static AcpAgentSessionFixture CreateSideHeldAuthenticationAdapter() => Create(
		"fake",
		"Side authentication ACP",
		ExecutablePath("tools", "Weavie.FakeAcp", "weavie-fake-acp"),
		new Dictionary<string, string>(StringComparer.Ordinal) {
			["WEAVIE_FAKE_ACP_MODE"] = "side-held-authentication",
		},
		allowAllPermissions: true,
		persistedSessionId: null,
		failSessionPersistence: false);

	public static AcpAgentSessionFixture CreateMirroredModeAdapter() => Create(
		"fake",
		"Mirrored mode ACP",
		ExecutablePath("tools", "Weavie.FakeAcp", "weavie-fake-acp"),
		new Dictionary<string, string>(StringComparer.Ordinal) {
			["WEAVIE_FAKE_ACP_MODE"] = "mirrored-mode",
		},
		allowAllPermissions: true,
		persistedSessionId: null,
		failSessionPersistence: false);

	public static AcpAgentSessionFixture CreateModelEffortAdapter() => Create(
		"fake",
		"Model effort ACP",
		ExecutablePath("tools", "Weavie.FakeAcp", "weavie-fake-acp"),
		new Dictionary<string, string>(StringComparer.Ordinal) {
			["WEAVIE_FAKE_ACP_MODE"] = "model-effort",
		},
		allowAllPermissions: true,
		persistedSessionId: null,
		failSessionPersistence: false);

	public static AcpAgentSessionFixture CreateMinimalCapabilitiesAdapter() => Create(
		"fake",
		"Minimal ACP",
		ExecutablePath("tools", "Weavie.FakeAcp", "weavie-fake-acp"),
		new Dictionary<string, string>(StringComparer.Ordinal) {
			["WEAVIE_FAKE_ACP_MODE"] = "minimal-capabilities",
		},
		allowAllPermissions: true,
		persistedSessionId: null,
		failSessionPersistence: false);

	public static AcpAgentSessionFixture CreateWithEmbeddedContext(bool enabled) => enabled
		? Create(allowAllPermissions: true, persistedSessionId: null)
		: Create(
			"fake",
			"ACP without embedded context",
			ExecutablePath("tools", "Weavie.FakeAcp", "weavie-fake-acp"),
			new Dictionary<string, string>(StringComparer.Ordinal) {
				["WEAVIE_FAKE_ACP_MODE"] = "no-embedded-context",
			},
			allowAllPermissions: true,
			persistedSessionId: null,
			failSessionPersistence: false);

	public static AcpAgentSessionFixture CreateFlattenReplayAdapter(string? persistedSessionId) => Create(
		"fake", "Flattened ACP", ExecutablePath("tools", "Weavie.FakeAcp", "weavie-fake-acp"),
		new Dictionary<string, string>(StringComparer.Ordinal) { ["WEAVIE_FAKE_ACP_MODE"] = "flatten-replay" },
		allowAllPermissions: true, persistedSessionId, failSessionPersistence: false);

	public static AcpAgentSessionFixture CreateWithoutForkCommands() => Create(
		"fake", "ACP with distinct fork commands", ExecutablePath("tools", "Weavie.FakeAcp", "weavie-fake-acp"),
		new Dictionary<string, string>(StringComparer.Ordinal) { ["WEAVIE_FAKE_ACP_MODE"] = "side-no-commands" },
		allowAllPermissions: true, persistedSessionId: null, failSessionPersistence: false);

	public static AcpAgentSessionFixture CreateResumeOnlyAdapter(string persistedSessionId, long turnNumber) {
		var fixture = Create(
			"fake",
			"Resume-only ACP",
			ExecutablePath("tools", "Weavie.FakeAcp", "weavie-fake-acp"),
			new Dictionary<string, string>(StringComparer.Ordinal) {
				["WEAVIE_FAKE_ACP_MODE"] = "resume-only",
			},
			allowAllPermissions: true,
			persistedSessionId: null,
			failSessionPersistence: false);
		SeedSession(fixture.Sessions, "fake", fixture.Workspace, persistedSessionId, turnNumber);
		return fixture;
	}

	public static AcpAgentSessionFixture CreateTerminalAuthenticationAdapter() =>
		CreateTerminalAuthenticationAdapter("terminal-authentication");

	public static AcpAgentSessionFixture CreateSideTerminalAuthenticationAdapter() =>
		CreateTerminalAuthenticationAdapter("side-terminal-authentication");

	private static AcpAgentSessionFixture CreateTerminalAuthenticationAdapter(string mode) {
		string executable = ExecutablePath("tools", "Weavie.FakeAcp", "weavie-fake-acp");
		var environment = new Dictionary<string, string>(StringComparer.Ordinal) {
			["WEAVIE_FAKE_ACP_MODE"] = mode,
		};
		return Create(
			"fake",
			"Terminal authentication ACP",
			executable,
			environment,
			allowAllPermissions: true,
			persistedSessionId: null,
			failSessionPersistence: false,
			new RecordingAuthenticationTerminal());
	}

	public static AcpAgentSessionFixture CreateCrashingTerminalAuthenticationAdapter(out HeldAuthenticationTerminal terminal) {
		terminal = new HeldAuthenticationTerminal();
		return Create(
			"fake",
			"Crashing terminal authentication ACP",
			ExecutablePath("tools", "Weavie.FakeAcp", "weavie-fake-acp"),
			new Dictionary<string, string>(StringComparer.Ordinal) {
				["WEAVIE_FAKE_ACP_MODE"] = "crashing-terminal-authentication",
			},
			allowAllPermissions: true,
			persistedSessionId: null,
			failSessionPersistence: false,
			terminal);
	}

	public static AcpAgentSessionFixture CreateHeldCloseAdapter() => Create(
		"fake",
		"Nonresponsive close ACP",
		ExecutablePath("tools", "Weavie.FakeAcp", "weavie-fake-acp"),
		new Dictionary<string, string>(StringComparer.Ordinal) {
			["WEAVIE_FAKE_ACP_MODE"] = "held-close",
		},
		allowAllPermissions: true,
		persistedSessionId: null,
		failSessionPersistence: false);

	public static AcpAgentSessionFixture CreateNoCloseAdapter() => Create(
		"fake", "ACP without session close", ExecutablePath("tools", "Weavie.FakeAcp", "weavie-fake-acp"),
		new Dictionary<string, string>(StringComparer.Ordinal) { ["WEAVIE_FAKE_ACP_MODE"] = "no-close" },
		allowAllPermissions: true, persistedSessionId: null, failSessionPersistence: false);

	public static AcpAgentSessionFixture CreateForkIgnoresMessageAdapter() => Create(
		"fake", "Whole-fork ACP", ExecutablePath("tools", "Weavie.FakeAcp", "weavie-fake-acp"),
		new Dictionary<string, string>(StringComparer.Ordinal) { ["WEAVIE_FAKE_ACP_MODE"] = "fork-ignores-message" },
		allowAllPermissions: true, persistedSessionId: null, failSessionPersistence: false);

	public static AcpAgentSessionFixture CreateHeldForkAdapter(bool authenticationRequired) => Create(
		"fake", "Held fork ACP",
		ExecutablePath("tools", "Weavie.FakeAcp", "weavie-fake-acp"),
		new Dictionary<string, string>(StringComparer.Ordinal) {
			["WEAVIE_FAKE_ACP_MODE"] = authenticationRequired ? "held-fork-authentication" : "held-fork",
		},
		allowAllPermissions: true, persistedSessionId: null, failSessionPersistence: false);

	public static AcpAgentSessionFixture CreateNonLaunchingAdapter(out string executable) {
		executable = Path.Combine(
			Path.GetTempPath(),
			$"weavie-invalid-acp-{Guid.NewGuid():N}{(OperatingSystem.IsWindows() ? ".exe" : string.Empty)}");
		File.WriteAllText(executable, "not an executable");
		if (!OperatingSystem.IsWindows()) {
			File.SetUnixFileMode(
				executable,
				UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
		}
		return Create(
			"fake",
			"Invalid ACP",
			executable,
			new Dictionary<string, string>(StringComparer.Ordinal),
			allowAllPermissions: true,
			persistedSessionId: null,
			failSessionPersistence: false);
	}

	// The first launch fails; every launch after repair starts the fake agent.
	public static AcpAgentSessionFixture CreateLaunchFailingUntilRepaired(out Action repair) {
		bool repaired = false;
		repair = () => Volatile.Write(ref repaired, true);
		string unlaunchable = Path.Combine(Path.GetTempPath(), $"weavie-missing-acp-{Guid.NewGuid():N}");
		return Create(
			"fake",
			"Repairable ACP",
			ExecutablePath("tools", "Weavie.FakeAcp", "weavie-fake-acp"),
			new Dictionary<string, string>(StringComparer.Ordinal),
			allowAllPermissions: true,
			persistedSessionId: null,
			failSessionPersistence: false,
			UnavailableAgentAuthenticationTerminal.Instance,
			definition => () => Volatile.Read(ref repaired) ? definition : definition with { Command = unlaunchable });
	}

	private static AcpAgentSessionFixture Create(
		string providerId,
		string providerName,
		string executable,
		IReadOnlyDictionary<string, string> environment,
		bool allowAllPermissions,
		string? persistedSessionId,
		bool failSessionPersistence) => Create(
		providerId,
		providerName,
		executable,
		environment,
		allowAllPermissions,
		persistedSessionId,
		failSessionPersistence,
		UnavailableAgentAuthenticationTerminal.Instance);

	private static AcpAgentSessionFixture Create(
		string providerId,
		string providerName,
		string executable,
		IReadOnlyDictionary<string, string> environment,
		bool allowAllPermissions,
		string? persistedSessionId,
		bool failSessionPersistence,
		IAgentAuthenticationTerminal authenticationTerminal) => Create(
		providerId,
		providerName,
		executable,
		environment,
		allowAllPermissions,
		persistedSessionId,
		failSessionPersistence,
		authenticationTerminal,
		static definition => () => definition);

	private static AcpAgentSessionFixture Create(
		string providerId,
		string providerName,
		string executable,
		IReadOnlyDictionary<string, string> environment,
		bool allowAllPermissions,
		string? persistedSessionId,
		bool failSessionPersistence,
		IAgentAuthenticationTerminal authenticationTerminal,
		Func<AcpAgentDefinition, Func<AcpAgentDefinition>> launches) {
		var directory = new TempDirectory("weavie-acp-tests");
		// A subdirectory, so the fake's "outside the workspace" files still land inside the owned directory.
		string workspace = directory.CreateDirectory("workspace");
		var processEnvironment = new Dictionary<string, string>(environment, StringComparer.Ordinal) {
			["WEAVIE_ROOT"] = directory.Combine("weavie"),
		};
		var fileSystem = new LocalFileSystem();
		var settings = CoreSettings.CreateStore(directory.Combine("settings.toml"), enableWatcher: false);
		settings.Set(
			AgentSettings.AllowAllPermissions,
			JsonSerializer.SerializeToElement(allowAllPermissions));
		// Off, so a test reading the prompt on the wire sees what it submitted; AcpFindingTests turns them on.
		settings.Set(AgentSettings.PinFindings, JsonSerializer.SerializeToElement(false));
		settings.Set(AgentSettings.PreferVisuals, JsonSerializer.SerializeToElement(false));
		var commandRegistry = CoreCommands.CreateRegistry();
		var keybindings = new KeybindingStore(
			commandRegistry,
			directory.Combine("keybindings.json"),
			enableWatcher: false);
		var editor = new EditorStore();
		var workflowCatalog = new WorkflowCatalog(workspace, directory.Combine("personal-workflows"), Core.WeaviePaths.RepositoryWorkflowsDir(workspace));
		var workflowPort = new RecordingWorkflowPort();
		var workflow = new WorkflowRunner(
			workflowCatalog, NoWorkflowRoles.Instance, new WorkflowRunStore(fileSystem, directory.Combine("workflow-run.json")),
			new UnusedWorkflowDecider(), new WorkflowFileReader(fileSystem), workflowPort,
			WeavieWorkflows.Environment(settings, workspace, id => Path.Combine(workspace, "documents", id)));
		var reviewHints = new ReviewHintStore(fileSystem, workspace, new MemoryReviewPersistence(), providerName, _ => { }, _ => { });
		var usage = new RecordingModelAccount();
		IFileSystem sessionFileSystem = failSessionPersistence
			? new AtomicWriteFailureFileSystem(fileSystem)
			: fileSystem;
		var roles = new WorkflowRoleStore(sessionFileSystem, directory.Combine("workflow-roles.json"));
		var registry = new CapabilityRegistryHost(
			AgentSessionCredential.Create(),
			FakeDiffPresenter.AlwaysKeep(),
			[workspace],
			"weavie-test",
			new McpCapabilities {
				ExposeIdeTools = true,
				ModelAccount = usage,
				SettingsWorkspaceRoot = workspace,
				SettingsTools = new SettingsTools(settings, "test-machine"),
				Device = TestDevice.Home(settings),
				Layout = new LayoutStore(fileSystem, LayoutPanes.CreateRegistry(), directory.Combine("layout.json")),
				Editor = editor,
				Commands = new CommandDispatcher(commandRegistry),
				Keybindings = keybindings,
				Sessions = NoSessionPeers.Instance,
				Agents = AgentConsultation.None,
				Connectors = Weavie.Core.Connectors.ConnectorCalls.None,
				ReviewHints = reviewHints,
				Walkthroughs = new WalkthroughCapture(fileSystem, workspace, _ => false),
				Workflows = new SessionWorkflowRegistry(workflowCatalog, workflow, roles),
				Scripts = ScriptRegistry.None,
			});
		var store = new AcpSessionStore(directory.Combine("acp-conversations.db"));
		if (failSessionPersistence) {
			store.ReadConversations(providerId, workspace);
			using var database = new SqliteConnection($"Data Source={store.FilePath};Pooling=False");
			database.Open();
			using var failure = database.CreateCommand();
			failure.CommandText = "CREATE TRIGGER deny_turn BEFORE UPDATE ON conversations WHEN json_extract(NEW.state, '$.TurnNumber') > 0 BEGIN SELECT RAISE(ABORT, 'persistence failure'); END";
			failure.ExecuteNonQuery();
		}
		var controls = new TestSessionControls(roles, new SessionAgentControls(providerId, null, AgentSeed.Default, new AgentControlDefaults(roles)));
		if (persistedSessionId is not null) SeedSession(store, providerId, workspace, persistedSessionId, 0);
		var events = new RecordingAgentEventSink();
		var controlHold = new TestControlHold();
		var definition = new AcpAgentDefinition {
			Id = providerId,
			Name = providerName,
			Command = executable,
			Arguments = [],
			Environment = processEnvironment,
		};
		var output = new RecordingConversationOutput(providerId);
		var session = new AcpAgentSession(
			new AgentSessionContext {
				Output = new ConversationOutput(output),
				Settings = settings,
				Workspace = workspace,
				FileSystem = fileSystem,
				Registry = registry,
				DiffPresenter = FakeDiffPresenter.AlwaysKeep(),
				Editor = editor,
				Runtime = new HostRuntimeInfo(HostTransport.Local, Managed: false, "test"),
				ScriptLibrary = new ScriptLibrary(DiskScriptLibraryFiles.Instance, directory.Combine("personal-scripts"), directory.Combine("repository-scripts")),
				Controls = controls.Session,
				Events = events,
				CurrentSessionId = static () => "test-session",
				AuthenticationTerminal = authenticationTerminal,
				Bindings = new AgentConversationBindings(registry, new WorkflowStageContext(workflow), controlHold, workflow.CaptureStageCall),
			},
			launches(definition),
			store,
			events.Logs.Enqueue);
		return new AcpAgentSessionFixture(
			directory,
			settings,
			keybindings,
			editor,
			store,
			controls,
			session,
			output,
			events,
			authenticationTerminal,
			reviewHints,
			workflow,
			workflowPort,
			controlHold, registry) { Usage = usage };
	}

	internal static void SeedSession(AcpSessionStore store, string provider, string workspace, string sessionId, long turnNumber) =>
		store.Save(provider, workspace, new() {
			ConversationId = string.Empty,
			SessionId = sessionId,
			TurnNumber = turnNumber,
			AnchorTurnNumber = 0,
			InitialPrompt = string.Empty,
			GuidanceSent = true,
			PlanTurns = new Dictionary<string, string>(),
			Failed = false,
		});

	public void Start() {
		Session.Restore();
		if (Session.Output.ReadHistory(null, null).Messages.Count > 0) _output.Resets.Writer.TryWrite(true);
		Session.Start();
	}

	public async Task<AgentControlState> StartAsync() {
		Start();
		return await WaitForControlsAsync(state => state.Ready).ConfigureAwait(false);
	}

	public async Task<AgentPaneMessage> WaitForMessageAsync(Func<AgentPaneMessage, bool> predicate) {
		ArgumentNullException.ThrowIfNull(predicate);
		if (_output.History.LastOrDefault(predicate) is { } existing) return existing;
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
		while (true) {
			var message = await _output.Messages.Reader.ReadAsync(timeout.Token).ConfigureAwait(false);
			if (predicate(message)) return message;
		}
	}

	public Task<AgentPaneMessage> WaitForHeldToolAsync() => WaitForHeldToolAsync(_ => true);

	public Task<AgentPaneMessage> WaitForHeldToolAsync(Func<AgentPaneMessage, bool> predicate) =>
		WaitForMessageAsync(message => message.Type == "item-started" && message.ItemType == "tool"
			&& message.Summary == "Waiting for steering" && predicate(message));

	public Task<AgentControlState> WaitForControlsAsync(Func<AgentControlState, bool> predicate) =>
		ReadAsync(_controls.Reader, predicate);

	public Task<IReadOnlyList<AgentTurnSubmission>> WaitForQueueAsync(
		Func<IReadOnlyList<AgentTurnSubmission>, bool> predicate) => ReadAsync(_queues.Reader, predicate);

	public async Task<IReadOnlyList<AgentPaneMessage>> WaitForSnapshotAsync() {
		await ReadAsync(_output.Resets.Reader, _ => true);
		return Rows();
	}

	/// <summary>The session's current transcript rows.</summary>
	public IReadOnlyList<AgentPaneMessage> Rows() => [.. Session.Output.ReadHistory(null, null).Messages.Select(record => record.Message)];

	/// <summary>Submits <paramref name="text"/> and waits for primary turn <paramref name="turn"/> to complete.</summary>
	public async Task TurnAsync(string text, int turn) {
		Submit(text);
		await WaitForMessageAsync(message => message.Type == "turn-completed" && message.TurnId == turn.ToString(System.Globalization.CultureInfo.InvariantCulture));
	}

	public void Submit(string text) => Session.Submit(Prompt(text));

	public void AskAside(string text) => Session.AskAside(fork: true, Prompt(text));

	public void ReplyAside(string conversationId, string text) => Session.ReplyAside(conversationId, Prompt(text));

	private static AgentTurnSubmission Prompt(string text) => AgentTurnSubmission.Prompt(text);

	public void Deliver(WorkflowKickoff kickoff, IReadOnlyList<WorkflowTurnImage> images) => Session.Submit(kickoff.Submission(images));

	public void SubmitCommand(string name, string text) => Session.Submit(new AgentTurnSubmission {
		Id = Guid.NewGuid().ToString("N"),
		Text = text,
		Kind = AgentTurnSubmissionKind.ProviderCommand,
		CommandName = name,
		Attachments = [],
	});

	public async ValueTask DisposeAsync() {
		await Session.DisposeAsync().ConfigureAwait(false);
		await Registry.DisposeAsync().ConfigureAwait(false);
		Workflow.Dispose();
		await _authenticationTerminal.DisposeAsync().ConfigureAwait(false);
		_keybindings.Dispose();
		Settings.Dispose();
		_directory.Dispose();
	}

	private static async Task<T> ReadAsync<T>(ChannelReader<T> reader, Func<T, bool> predicate) {
		ArgumentNullException.ThrowIfNull(predicate);
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
		while (true) {
			var value = await reader.ReadAsync(timeout.Token).ConfigureAwait(false);
			if (predicate(value)) return value;
		}
	}

	internal static string ExecutablePath(string topLevel, string project, string executable) {
		var targetDirectory = new DirectoryInfo(AppContext.BaseDirectory);
		string configuration = targetDirectory.Parent?.Name
			?? throw new InvalidOperationException("The test output configuration cannot be resolved.");
		string root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../.."));
		return Path.Combine(
			root,
			topLevel,
			project,
			"bin",
			configuration,
			"net10.0",
			OperatingSystem.IsWindows() ? executable + ".exe" : executable);
	}

	private sealed class AtomicWriteFailureFileSystem(IFileSystem inner) : IFileSystem {
		public bool FileExists(string path) => inner.FileExists(path);
		public bool DirectoryExists(string path) => inner.DirectoryExists(path);
		public bool TryGetStat(string path, out FileStat stat) => inner.TryGetStat(path, out stat);
		public IReadOnlyList<DirectoryEntry> EnumerateDirectory(string path) => inner.EnumerateDirectory(path);
		public string ReadAllText(string path) => inner.ReadAllText(path);
		public bool TryReadAllText(string path, out string contents) => inner.TryReadAllText(path, out contents);
		public byte[] ReadAllBytes(string path) => inner.ReadAllBytes(path);
		public void WriteAllText(string path, string contents) => inner.WriteAllText(path, contents);
		public void WriteAllBytes(string path, byte[] contents) => inner.WriteAllBytes(path, contents);
		public void AppendAllText(string path, string contents) => inner.AppendAllText(path, contents);
		public void WriteAllTextAtomic(string path, string contents) =>
			throw new IOException("Synthetic ACP session persistence failure.");
		public IDisposable HoldForWrite(string path) => inner.HoldForWrite(path);
		public void DeleteFile(string path) => inner.DeleteFile(path);
	}
}

internal sealed class RecordingAuthenticationTerminal : IAgentAuthenticationTerminal {
	public AgentLaunch? Launch { get; private set; }

	public Task<AgentProcessExit> RunAsync(AgentLaunch launch, CancellationToken ct) {
		ArgumentNullException.ThrowIfNull(launch);
		ct.ThrowIfCancellationRequested();
		Launch = launch;
		if (!launch.Arguments.Contains("terminal-login", StringComparer.Ordinal)
			|| !launch.Environment.TryGetValue("FAKE_LOGIN", out string? value)
			|| value != "1") {
			return Task.FromResult(new AgentProcessExit { ExitCode = 2, Unexpected = false });
		}
		File.WriteAllText(Path.Combine(launch.WorkingDirectory, "terminal-authenticated"), string.Empty);
		return Task.FromResult(new AgentProcessExit { ExitCode = 0, Unexpected = false });
	}

	public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

// A terminal login that runs until released, then signs the fake agent in.
internal sealed class HeldAuthenticationTerminal : IAgentAuthenticationTerminal {
	private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
	private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);

	public Task Started => _started.Task;

	public void Release() => _released.TrySetResult();

	public async Task<AgentProcessExit> RunAsync(AgentLaunch launch, CancellationToken ct) {
		ArgumentNullException.ThrowIfNull(launch);
		_started.TrySetResult();
		await _released.Task.WaitAsync(ct).ConfigureAwait(false);
		File.WriteAllText(Path.Combine(launch.WorkingDirectory, "terminal-authenticated"), string.Empty);
		return new AgentProcessExit { ExitCode = 0, Unexpected = false };
	}

	public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

internal sealed class RecordingModelAccount : Weavie.Core.Usage.IModelAccount {
	public ConcurrentQueue<Weavie.Core.Usage.ModelAttempt> Attempts { get; } = [];
	public void Record(Weavie.Core.Usage.ModelAttempt attempt) => Attempts.Enqueue(attempt);
	public void Interval(Weavie.Core.Usage.UsageInterval interval) { }
}

internal sealed class RecordingAgentEventSink : IAgentEventSink {
	private readonly Channel<AgentEvent> _events = Channel.CreateUnbounded<AgentEvent>();
	private readonly Lock _blockGate = new();
	private RecordingAgentEventBlock? _block;

	public ConcurrentQueue<AgentEvent> Values { get; } = [];
	public ConcurrentQueue<string> Logs { get; } = [];
	public SessionStatusMachine Status { get; } = new();
	public event Action<AgentEvent>? Observed;

	public RecordingAgentEventBlock BlockNext<T>() where T : AgentEvent {
		lock (_blockGate) {
			if (_block is not null) throw new InvalidOperationException("An event block is already armed.");
			_block = new RecordingAgentEventBlock(value => value is T);
			return _block;
		}
	}

	public AgentEventFeedback Observe(AgentEvent value) {
		RecordingAgentEventBlock? block = null;
		lock (_blockGate) {
			if (_block?.Matches(value) == true) {
				block = _block;
				_block = null;
			}
		}
		if (block is not null) {
			block.Enter();
			block.WaitForRelease();
		}
		Status.Observe(value);
		Values.Enqueue(value);
		_events.Writer.TryWrite(value);
		Observed?.Invoke(value);
		return AgentEventFeedback.None;
	}

	public async Task<AgentEvent> WaitForAsync(Func<AgentEvent, bool> predicate) {
		ArgumentNullException.ThrowIfNull(predicate);
		if (Values.LastOrDefault(predicate) is { } existing) return existing;
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
		while (true) {
			var value = await _events.Reader.ReadAsync(timeout.Token).ConfigureAwait(false);
			if (predicate(value)) return value;
		}
	}
}

internal sealed class RecordingAgentEventBlock(Func<AgentEvent, bool> matches) {
	private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
	private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);

	public Task Entered => _entered.Task;
	public bool Matches(AgentEvent value) => matches(value);
	public void Enter() => _entered.TrySetResult();
	public void Release() => _released.TrySetResult();
	public void WaitForRelease() => _released.Task.GetAwaiter().GetResult();
}

internal sealed class RecordingWorkflowPort : IWorkflowRunPort {
	public ConcurrentQueue<WorkflowKickoff> Kickoffs { get; } = new();

	public void Kickoff(WorkflowKickoff turn, IReadOnlyList<WorkflowTurnImage> images) => Kickoffs.Enqueue(turn);

	public void Notify(string message) {
	}

	public string? Refusal(WorkflowLaunch launch) => null;
}

internal sealed class NoWorkflowRoles : IWorkflowRoleResolver {
	public static NoWorkflowRoles Instance { get; } = new();

	public IReadOnlyList<WorkflowAgent> Resolve(WorkflowDefinition definition) =>
		definition.Roles.Count == 0 ? [] : throw new WorkflowException("This test fills no roles.");
}

internal sealed class UnusedWorkflowDecider : IWorkflowDecider {
	public Task<WorkflowDecisionResult> DecideAsync(WorkflowDecisionRequest request, CancellationToken ct) =>
		throw new InvalidOperationException("No decision is expected.");
}

internal sealed class TestControlHold : IAgentControlHold {
	public ConcurrentDictionary<string, string> Held { get; } = new(StringComparer.Ordinal);

	public IReadOnlyDictionary<string, string> Values() => new Dictionary<string, string>(Held, StringComparer.Ordinal);
}

internal sealed class WorkflowStageContext(WorkflowRunner runner) : IAgentTurnContext {
	public string Compose() => runner.StageBlock();
}
