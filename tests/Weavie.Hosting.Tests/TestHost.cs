using System.Text.Json;
using Weavie.AcpDistribution;
using Weavie.AgentClientProtocol;
using Weavie.Core.Agents;
using Weavie.Core.Commands;
using Weavie.Core.Configuration;
using Weavie.Core.Credentials;
using Weavie.Core.Diagnostics;
using Weavie.Core.FileSystem;
using Weavie.Core.Inference;
using Weavie.Core.Mcp;
using Weavie.Core.Remote;
using Weavie.Core.Review;
using Weavie.Core.Search;
using Weavie.Core.Sessions;
using Weavie.Core.Shell;
using Weavie.Core.Terminal;
using Weavie.Core.Theming;
using Weavie.Core.Workspaces;
using Weavie.Hosting.Agents.Claude;
using Weavie.Hosting.Inference;
using Weavie.Hosting.Machines;
using Weavie.Hosting.Messaging;
using Weavie.Hosting.Web;

namespace Weavie.Hosting.Tests;

/// <summary>
/// A real <see cref="HostCore"/> over a throwaway git repo, wired to a <see cref="FakeHostBridge"/> and no-op
/// PTYs, so tests can drive web messages end-to-end and assert on what the host posts back. This exercises the
/// genuine session-routing paths (fs by path, the editor-session owner guard, LSP rebind on switch) rather than
/// a reimplementation of them. Requires <c>git</c> on PATH, like <c>WorktreeIntegrationTests</c>. Stores are
/// isolated to a temp dir (no watchers, no real ~/.weavie config); the IDE's own port-scoped lock/internals
/// files still land in the real Weavie dirs and are cleaned on dispose (lock) or harmlessly overwritten.
/// </summary>
internal sealed class TestHost : IAsyncDisposable {
	private static readonly ForgeUser Viewer = new("viewer", string.Empty);

	private static StaticPullRequestProvider NoPullRequests() => new([], [], Viewer);

	internal const string TestPageId = "test-page";
	private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
	private readonly TempDirectory _temp;
	public AcpSessionStore AcpSessions => _services.AcpSessions;
	public AgentProviderRegistry AgentProviders => _services.AgentProviders;

	/// <summary>What sessions of each provider start on.</summary>
	public AgentControlDefaults AgentDefaults => _services.AgentDefaults;

	/// <summary>Registers the fake ACP agent as provider <paramref name="id"/>, in <paramref name="mode"/>, keeping its state under <paramref name="root"/>.</summary>
	public void RegisterFakeAcp(string id, string mode, string root) => AgentProviders.Register(new AcpAgentProvider(
		new AcpAgentDefinition {
			Id = id,
			Name = id,
			Command = AcpAgentSessionFixture.ExecutablePath("tools", "Weavie.FakeAcp", "weavie-fake-acp"),
			Arguments = [],
			Environment = new Dictionary<string, string> { ["WEAVIE_FAKE_ACP_MODE"] = mode, ["WEAVIE_ROOT"] = root },
		},
		AcpSessions, TestAgentDefaults.At(root), _ => { }));

	/// <summary>Registers the fake connector helper agent as provider <paramref name="id"/>, steered by <paramref name="stateFile"/>.</summary>
	public void RegisterConnectorFake(string id, string stateFile) => AgentProviders.Register(new AcpAgentProvider(
		new AcpAgentDefinition {
			Id = id,
			Name = id,
			Command = AcpAgentSessionFixture.ExecutablePath("tools", "Weavie.FakeAcp", "weavie-fake-acp"),
			Arguments = ["connector", stateFile],
			Environment = new Dictionary<string, string>(StringComparer.Ordinal),
		},
		AcpSessions, TestAgentDefaults.At(Path.GetDirectoryName(stateFile)!), _ => { }));

	/// <summary>The host's connector calls.</summary>
	public Weavie.Core.Connectors.ConnectorCalls Connectors => _services.Connectors;

	private readonly HostServices _services;

	/// <summary>The app-global model catalog this host's sessions report into.</summary>
	internal AgentModelCatalog AgentModels => _services.AgentModels;

	/// <summary>The user's workflow roles.</summary>
	internal Weavie.Core.Workflows.WorkflowRoleStore WorkflowRoles => _services.WorkflowRoles;
	private readonly Dictionary<SessionAddress, JsonElement> _clientEditorSessions = [];
	private long _requestSequence;
	private string _selectedSlot = string.Empty;

	private TestHost(TempDirectory temp, string repoRoot, HostServices services, FakeHostBridge bridge, TestPlatform platform, HostCore core, ManualTimeProvider time, RecordingHttpHandler http, string credentialsDir) {
		_temp = temp;
		RepoRoot = repoRoot;
		_services = services;
		Bridge = bridge;
		Platform = platform;
		Core = core;
		Time = time;
		Http = http;
		CredentialsDir = credentialsDir;
		bridge.RequestResponder = RespondToViewRequest;
	}

	public FakeHostBridge Bridge { get; private set; }
	public TestPlatform Platform { get; private set; }
	public HostCore Core { get; private set; }
	public ManualTimeProvider Time { get; }

	/// <summary>The stub backing every connected service's HTTP calls (key validation + API); set its responder per test.</summary>
	public RecordingHttpHandler Http { get; }

	/// <summary>The temp credential store dir — a saved key is <c>&lt;id&gt;.key</c> here.</summary>
	public string CredentialsDir { get; }

	/// <summary>Saves <paramref name="key"/> for service <paramref name="id"/>, as a completed connect would.</summary>
	public void SaveCredential(string id, string key) => new FileCredentialStore(CredentialsDir).Save(id, new CredentialSecret(key));

	/// <summary>The workspace checkout (a git repo) this host is rooted at.</summary>
	public string RepoRoot { get; }

	/// <summary>The isolated ring behind <c>weavie.view.logs</c> — append lines to exercise the log viewer.</summary>
	public LogBuffer LogBuffer => _services.LogBuffer;

	/// <summary>The host's settings store, for a test to tweak a setting before it creates a session.</summary>
	public SettingsStore Settings => _services.Settings;

	public ThemeOverridesStore ThemeOverrides => _services.ThemeOverrides;

	public IEnumerable<JsonElement> UiDispatchFailures => Bridge.PostedEvents("notifications", "show")
		.Where(message => message.TryGetProperty("key", out var key) && key.GetString() == "ui-dispatch-failure");

	/// <summary>Builds a temp git repo, starts a host, and connects one message-bus client.</summary>
	public static Task<TestHost> StartAsync() => StartAsync(_ => { });

	/// <summary>Builds a started host with a test-controlled ACP registry catalog.</summary>
	public static async Task<TestHost> StartAsync(IAcpAgentCatalog acpAgents) {
		ArgumentNullException.ThrowIfNull(acpAgents);
		var host = Create(
			_ => { },
			NoPullRequests(),
			new InlineUiDispatcher(),
			NoopSystemNotificationChannel.Instance,
			static settings => InferenceComposition.CreateDisabled(settings),
			acpAgents);
		await host.Core.StartAsync().ConfigureAwait(false);
		await host.ConnectAsync().ConfigureAwait(false);
		return host;
	}

	/// <summary>Builds a live host over a test-controlled native notification channel.</summary>
	public static Task<TestHost> StartAsync(ISystemNotificationChannel notifications) =>
		StartAsync(notifications, new InlineUiDispatcher());

	/// <summary>Builds a live host over test-controlled native dialogs.</summary>
	public static async Task<TestHost> StartWithDialogsAsync(IHostDialogs dialogs) {
		ArgumentNullException.ThrowIfNull(dialogs);
		var host = Create(
			_ => { },
			NoPullRequests(),
			new InlineUiDispatcher(),
			NoopSystemNotificationChannel.Instance,
			static settings => InferenceComposition.CreateDisabled(settings),
			platform => platform.Dialogs = dialogs);
		await host.Core.StartAsync().ConfigureAwait(false);
		await host.ConnectAsync().ConfigureAwait(false);
		return host;
	}

	/// <summary>Builds a live host over test-controlled notification and UI-thread adapters.</summary>
	public static async Task<TestHost> StartAsync(
		ISystemNotificationChannel notifications,
		IUiDispatcher dispatcher) {
		ArgumentNullException.ThrowIfNull(notifications);
		ArgumentNullException.ThrowIfNull(dispatcher);
		var host = Create(
			_ => { },
			NoPullRequests(),
			dispatcher,
			notifications);
		await host.Core.StartAsync().ConfigureAwait(false);
		await host.ConnectAsync().ConfigureAwait(false);
		return host;
	}

	/// <summary>
	/// As <see cref="StartAsync()"/>, with test-specific repo setup run BEFORE the host starts. Git commands
	/// that write the index (add / commit / checkout) must happen here: once the host is live its own git
	/// activity (status refresh) races a concurrent writer's <c>index.lock</c>.
	/// </summary>
	public static Task<TestHost> StartAsync(Action<string> prepareRepo) => StartAsync(prepareRepo, sendReady: true);

	/// <summary>As <see cref="StartAsync(Action{string})"/>, with a test-controlled stateless inference service.</summary>
	public static async Task<TestHost> StartAsync(
		Action<string> prepareRepo,
		Func<SettingsStore, IInferenceService> inferenceFor) {
		ArgumentNullException.ThrowIfNull(inferenceFor);
		var host = Create(
			prepareRepo,
			NoPullRequests(),
			new InlineUiDispatcher(),
			NoopSystemNotificationChannel.Instance,
			inferenceFor);
		await host.Core.StartAsync().ConfigureAwait(false);
		await host.ConnectAsync().ConfigureAwait(false);
		return host;
	}

	/// <summary>As <see cref="StartAsync(Action{string})"/>, with deterministic pull requests exposed by the host.</summary>
	public static Task<TestHost> StartAsync(Action<string> prepareRepo, IReadOnlyList<PullRequestSummary> pullRequests) =>
		StartAsync(prepareRepo, new StaticPullRequestProvider(pullRequests, [], Viewer), sendReady: true);

	/// <summary>As <see cref="StartAsync(Action{string})"/>, with a test-controlled pull request provider.</summary>
	public static Task<TestHost> StartAsync(Action<string> prepareRepo, IPullRequestProvider pullRequests) =>
		StartAsync(prepareRepo, pullRequests, sendReady: true);

	/// <summary>
	/// As <see cref="StartAsync(Action{string})"/>, but only delivers the page's <c>ready</c> message when
	/// <paramref name="sendReady"/> is true. Pass false to assert on host behavior BEFORE a page connects (e.g.
	/// that a startup push is held rather than dropped), then call <c>Send</c> with a <c>ready</c> message.
	/// </summary>
	public static Task<TestHost> StartAsync(Action<string> prepareRepo, bool sendReady) =>
		StartAsync(prepareRepo, NoPullRequests(), sendReady);

	// Flaked 2026-07-19 ~16:09 UTC (https://github.com/Kapps/weavie/actions/runs/29694172917): every test in
	// this project failed from the very first one onward with FileNotFoundException loading
	// Microsoft.AspNetCore.Http out of HostCore.StartCoreAsync -> WorkspaceHttpServer.StartAsync. Investigated:
	// the identical SDK/runtime (10.0.302 / 10.0.10) on the very next main run
	// (https://github.com/Kapps/weavie/actions/runs/29695131021) passed clean, and the only commits in between
	// touched an unrelated web-bridge command and a different test's wait condition — nothing on this startup
	// path changed. Root cause is a one-off runner-side dotnet SDK extraction fault, not a code or test defect,
	// so no test-code change applies here.
	private static async Task<TestHost> StartAsync(Action<string> prepareRepo, IPullRequestProvider pullRequests, bool sendReady) {
		var host = Create(prepareRepo, pullRequests);
		await host.Core.StartAsync().ConfigureAwait(false);
		if (sendReady) {
			await host.ConnectAsync().ConfigureAwait(false);
		}

		return host;
	}

	/// <summary>Builds the real host graph without starting it, for startup/shutdown lifecycle tests.</summary>
	public static TestHost CreateUnstarted() => Create(_ => { }, NoPullRequests());

	/// <summary>Builds an unstarted host over a test-controlled UI dispatcher.</summary>
	public static TestHost CreateUnstarted(IUiDispatcher dispatcher) =>
		Create(_ => { }, NoPullRequests(), dispatcher);

	/// <summary>Builds an unstarted host whose page draws chrome for <paramref name="window"/>.</summary>
	public static TestHost CreateUnstarted(IShellWindow window) => CreateUnstarted(new InlineUiDispatcher(), window);

	/// <summary>Builds an unstarted host over a test-controlled UI dispatcher and window.</summary>
	public static TestHost CreateUnstarted(IUiDispatcher dispatcher, IShellWindow window) =>
		Create(
			_ => { },
			NoPullRequests(),
			dispatcher,
			NoopSystemNotificationChannel.Instance,
			static settings => InferenceComposition.CreateDisabled(settings),
			platform => platform.Window = window);

	/// <summary>Builds an unstarted host over a test-controlled native application menu.</summary>
	public static TestHost CreateUnstarted(IApplicationMenu applicationMenu) =>
		Create(
			_ => { },
			NoPullRequests(),
			new InlineUiDispatcher(),
			NoopSystemNotificationChannel.Instance,
			static settings => InferenceComposition.CreateDisabled(settings),
			platform => platform.ApplicationMenu = applicationMenu);

	private static TestHost Create(Action<string> prepareRepo, IPullRequestProvider pullRequests) =>
		Create(prepareRepo, pullRequests, new InlineUiDispatcher());

	private static TestHost Create(
		Action<string> prepareRepo,
		IPullRequestProvider pullRequests,
		IUiDispatcher dispatcher) =>
		Create(prepareRepo, pullRequests, dispatcher, NoopSystemNotificationChannel.Instance);

	private static TestHost Create(
		Action<string> prepareRepo,
		IPullRequestProvider pullRequests,
		IUiDispatcher dispatcher,
		ISystemNotificationChannel notifications) =>
		Create(
			prepareRepo,
			pullRequests,
			dispatcher,
			notifications,
			static settings => InferenceComposition.CreateDisabled(settings),
			EmptyAcpAgentCatalog.Instance);

	private static TestHost Create(
		Action<string> prepareRepo,
		IPullRequestProvider pullRequests,
		IUiDispatcher dispatcher,
		ISystemNotificationChannel notifications,
		Func<SettingsStore, IInferenceService> inferenceFor) =>
		Create(
			prepareRepo,
			pullRequests,
			dispatcher,
			notifications,
			inferenceFor,
			EmptyAcpAgentCatalog.Instance,
			static _ => { });

	private static TestHost Create(
		Action<string> prepareRepo,
		IPullRequestProvider pullRequests,
		IUiDispatcher dispatcher,
		ISystemNotificationChannel notifications,
		Func<SettingsStore, IInferenceService> inferenceFor,
		IAcpAgentCatalog acpAgents) =>
		Create(
			prepareRepo,
			pullRequests,
			dispatcher,
			notifications,
			inferenceFor,
			acpAgents,
			static _ => { });

	private static TestHost Create(
		Action<string> prepareRepo,
		IPullRequestProvider pullRequests,
		IUiDispatcher dispatcher,
		ISystemNotificationChannel notifications,
		Func<SettingsStore, IInferenceService> inferenceFor,
		Action<TestPlatform> configurePlatform) =>
		Create(
			prepareRepo,
			pullRequests,
			dispatcher,
			notifications,
			inferenceFor,
			EmptyAcpAgentCatalog.Instance,
			configurePlatform);

	private static TestHost Create(
		Action<string> prepareRepo,
		IPullRequestProvider pullRequests,
		IUiDispatcher dispatcher,
		ISystemNotificationChannel notifications,
		Func<SettingsStore, IInferenceService> inferenceFor,
		IAcpAgentCatalog acpAgents,
		Action<TestPlatform> configurePlatform) {
		var temp = new TempDirectory("weavie-host-it");
		string repo = temp.CreateDirectory("repo");
		TempGitRepo.InitCommitted(repo);
		prepareRepo(repo);

		EnsureRelayBinary();
		// Keep tests hermetic: never spawn the developer's real login shell or import its rc-file environment.
		LoginShellEnvironment.MarkImported();

		var http = new RecordingHttpHandler();
		string credentialsDir = temp.Combine("credentials");
		var services = IsolatedServices(temp.Path, http, credentialsDir, pullRequests, inferenceFor, acpAgents);
		var bridge = new FakeHostBridge();
		var platform = new TestPlatform(bridge, dispatcher) { Notifications = notifications };
		configurePlatform(platform);
		var time = new ManualTimeProvider();
		var core = new HostCore(
			platform,
			services,
			new Workspace.Local(repo),
			WorkspaceHttpServerOptions.Native(temp.Combine("wwwroot")),
			UnavailableWorkspaceWebSocketBridge.Instance,
			time);
		return new TestHost(temp, repo, services, bridge, platform, core, time, http, credentialsDir);
	}

	/// <summary>The workspace-checkout session's incarnation, used by media URLs.</summary>
	public string WorkspaceIncarnation => WorkspaceSession.Incarnation;

	/// <summary>The ordinary live session attached to the user-owned workspace checkout.</summary>
	public HostSession WorkspaceSession => Core.WorkspaceSessionForTest
		?? throw new InvalidOperationException("The workspace session is not live.");

	/// <summary>The session selected by this test client; selection never enters <see cref="HostCore"/>.</summary>
	public HostSession SelectedSession => Session(_selectedSlot);

	/// <summary>The id of the slot named by its branch label, or <paramref name="slot"/> when it already is an id.</summary>
	public string SlotId(string slot) => Core.SlotIdForTest(slot) ?? slot;

	/// <summary>The latest published session catalog, empty before the first one.</summary>
	public IReadOnlyList<JsonElement> SessionCatalog =>
		Bridge.LastEvent("sessions", "catalog") is { } catalog ? [.. catalog.EnumerateArray()] : [];

	/// <summary>The branch label of every session on the latest published catalog.</summary>
	public IReadOnlyList<string?> SessionLabels => [.. SessionCatalog.Select(entry => entry.GetProperty("branch").GetString())];

	/// <summary>The latest published catalog entry of the session with this branch label.</summary>
	public JsonElement CatalogEntry(string label) =>
		SessionCatalog.Single(entry => entry.GetProperty("branch").GetString() == label);

	/// <summary>Returns one exact live session slot, named by its id or its branch label.</summary>
	public HostSession Session(string slot) =>
		Core.SessionForTest(slot) ?? throw new InvalidOperationException($"Session '{slot}' is not live.");

	/// <summary>Selects one exact live session in the test client and updates its host view binding.</summary>
	public void SelectSession(string slot) {
		var session = Session(slot);
		_selectedSlot = session.SlotId;
		SessionEvent(session, "view", "attach", new { pageEpoch = "test-page" });
	}

	/// <summary>Selects the ordinary session attached to the workspace checkout.</summary>
	public void SelectWorkspaceSession() => SelectSession(WorkspaceSession.SlotId);

	/// <summary>Creates a worktree-backed session from this client's selected source and selects the result.</summary>
	public Task<CommandResult> CreateSessionAsync(string branch) =>
		CreateSessionAsync(new NewSessionRequest {
			Branch = branch,
			Base = "main",
			Existing = false,
		});

	/// <summary>Creates a worktree-backed session from this client's selected source and selects the result.</summary>
	public async Task<CommandResult> CreateSessionAsync(NewSessionRequest request) {
		var result = await SelectedSession.Commands.InvokeAsync(
			SessionCommands.NewSession,
			JsonSerializer.Serialize(request, JsonOptions),
			CancellationToken.None).ConfigureAwait(false);
		if (result.Ok && request.Branch is { Length: > 0 } branch && Core.SessionForTest(branch) is not null) {
			SelectSession(branch);
		}

		return result;
	}

	/// <summary>Invokes a command through one exact session-owned dispatcher.</summary>
	public Task<CommandResult> InvokeCommandAsync(
		string slot,
		string command,
		object args,
		CancellationToken ct) =>
		Session(slot).Commands.InvokeAsync(command, JsonSerializer.Serialize(args, JsonOptions), ct);

	/// <summary>Invokes a command through this client's exact selected session bus.</summary>
	public async Task<CommandResult> InvokeClientCommandAsync(string command, object args) {
		var wire = await SessionRequestAsync<JsonElement>(
			SelectedSession,
			"commands",
			"invoke",
			new {
				id = command,
				args = JsonSerializer.SerializeToElement(args, JsonOptions),
			}).ConfigureAwait(false);
		string? dataJson = wire.TryGetProperty("data", out var data)
			&& data.ValueKind is not JsonValueKind.Null and not JsonValueKind.Undefined
				? data.GetRawText()
				: null;
		return new CommandResult(
			wire.GetProperty("ok").GetBoolean(),
			wire.GetProperty("message").ValueKind == JsonValueKind.String
				? wire.GetProperty("message").GetString()
				: null,
			wire.GetProperty("error").ValueKind == JsonValueKind.String
				? wire.GetProperty("error").GetString()
				: null) {
			DataJson = dataJson,
		};
	}

	/// <summary>Unloads one exact slot through the selected session's command dispatcher.</summary>
	public async Task<CommandResult> UnloadSessionAsync(string slot) {
		var result = await InvokeCommandAsync(
			_selectedSlot,
			SessionCommands.UnloadSession,
			new { id = SlotId(slot) },
			CancellationToken.None).ConfigureAwait(false);
		if (result.Ok && _selectedSlot == SlotId(slot)) {
			SelectWorkspaceSession();
		}

		return result;
	}

	/// <summary>Deletes or classifies one exact slot through the selected session's command dispatcher.</summary>
	public Task<CommandResult> DeleteSessionAsync(string slot, bool force, bool classify) =>
		InvokeCommandAsync(
			_selectedSlot,
			SessionCommands.DeleteSession,
			new { id = SlotId(slot), force, classify, reason = "test cleanup" },
			CancellationToken.None);

	/// <summary>Performs the host hello and session sync sequence used by a real client connection.</summary>
	public async Task ConnectAsync() {
		var hello = await HostRequestAsync<JsonElement>("connection", "hello", new { }).ConfigureAwait(false);
		_selectedSlot = hello.GetProperty("sessions").EnumerateArray()
			.First(entry => entry.TryGetProperty("address", out var address)
				&& address.ValueKind == JsonValueKind.Object)
			.GetProperty("id").GetString()!;
		foreach (var entry in hello.GetProperty("sessions").EnumerateArray()) {
			if (!entry.TryGetProperty("address", out var address)
				|| address.ValueKind != JsonValueKind.Object) {
				continue;
			}

			var session = Session(entry.GetProperty("id").GetString()!);
			await SessionRequestAsync<JsonElement>(
				session,
				"lifecycle",
				"sync",
				new { }).ConfigureAwait(false);
		}

		if (Core.WorkspaceSessionForTest is { } workspaceSession) {
			SelectSession(workspaceSession.SlotId);
		} else {
			string slot = Bridge.LastEvent("sessions", "catalog")!.Value
				.EnumerateArray()
				.First(entry => entry.GetProperty("loaded").GetBoolean())
				.GetProperty("id").GetString()!;
			SelectSession(slot);
		}
	}

	/// <summary>
	/// Whether a page downloading <paramref name="session"/>'s file list gets one. It gets none when the host
	/// answers "not found" and none when the session closes under the request, whichever notices a deleted folder first.
	/// </summary>
	public async Task<bool> RequestFileListAsync(HostSession session) {
		try {
			return await Core.WriteFileIndexAsync(session.Address, null, () => Stream.Null, CancellationToken.None);
		} catch (OperationCanceledException) when (session.Background.Stopping.IsCancellationRequested) {
			return false;
		}
	}

	/// <summary>Publishes a session event from the test client.</summary>
	public void SessionEvent(HostSession session, string feature, string name, object payload) {
		var element = JsonSerializer.SerializeToElement(payload, JsonOptions);
		if (feature == "editor"
			&& name == "sessionChanged"
			&& element.TryGetProperty("session", out var editorSession)) {
			_clientEditorSessions[session.Address] = editorSession.Clone();
			if (!element.TryGetProperty("basis", out _)) {
				element = JsonSerializer.SerializeToElement(
					new { session = editorSession, basis = Bridge.EditorRevision(session.Address) },
					JsonOptions);
			}
		}

		SendEnvelope(MessageEnvelope.Event(
			MessageScope.Session,
			session.Address,
			feature,
			name,
			element).ToJson());
	}

	/// <summary>Publishes a host event from the test client.</summary>
	public void HostEvent(string feature, string name, object payload) {
		EnqueueHostEvent(feature, name, payload);
		DrainMessages();
	}

	/// <summary>Queues a host event without waiting behind an intentionally blocked handler.</summary>
	public void EnqueueHostEvent(string feature, string name, object payload) =>
		Bridge.Receive(new WebPeer(TestPageId), MessageEnvelope.Event(
			MessageScope.Host,
			null,
			feature,
			name,
			JsonSerializer.SerializeToElement(payload, JsonOptions)).ToJson());

	/// <summary>Requests a response from one exact session.</summary>
	public Task<T> SessionRequestAsync<T>(
		HostSession session,
		string feature,
		string name,
		object payload) =>
		RequestAsync<T>(MessageScope.Session, session.Address, feature, name, payload);

	/// <summary>Diffs <paramref name="session"/> against <paramref name="reference"/>, as its page runs the command.</summary>
	public Task<JsonElement> DiffAgainstAsync(HostSession session, string reference) =>
		SessionRequestAsync<JsonElement>(session, "commands", "invoke", new { id = CoreCommands.DiffAgainst, args = new { @ref = reference } });

	/// <summary>Requests a response from the host bus.</summary>
	public Task<T> HostRequestAsync<T>(string feature, string name, object payload) =>
		RequestAsync<T>(MessageScope.Host, null, feature, name, payload);

	private async Task<T> RequestAsync<T>(
		MessageScope scope,
		SessionAddress? address,
		string feature,
		string name,
		object payload) {
		string id = $"test-{Interlocked.Increment(ref _requestSequence)}";
		SendEnvelope(MessageEnvelope.Request(
			scope,
			address,
			id,
			feature,
			name,
			JsonSerializer.SerializeToElement(payload, JsonOptions)).ToJson());
		var response = await Wait.ForReferenceAsync(() => Response(id)).ConfigureAwait(false);
		if (response.Error is { } error) {
			throw new InvalidOperationException(error);
		}

		return response.Payload.Deserialize<T>(JsonOptions)!;
	}

	private MessageEnvelope? Response(string requestId) {
		foreach (string json in Bridge.Posted.Reverse()) {
			if (MessageEnvelope.TryParse(json, out var envelope)
				&& envelope is { Kind: MessageKind.Response }
				&& envelope.RequestId == requestId) {
				return envelope;
			}
		}

		return null;
	}

	private void SendEnvelope(string json) {
		Bridge.Receive(new WebPeer(TestPageId), json);
		DrainMessages();
	}

	public void DrainMessages() =>
		Core.DrainMessageIngressAsync(CancellationToken.None).GetAwaiter().GetResult();

	private FakeWebResponse? RespondToViewRequest(MessageEnvelope request) {
		if (request.Feature != "editor" || request.Name != "flush" || request.Session is not { } address) {
			return null;
		}

		var session = _clientEditorSessions.TryGetValue(address, out var current)
			? current
			: JsonSerializer.SerializeToElement(new { active = (string?)null, open = Array.Empty<object>() });
		return new FakeWebResponse(
			JsonSerializer.SerializeToElement(new { session, basis = Bridge.EditorRevision(address) }, JsonOptions),
			null);
	}

	/// <summary>
	/// Simulates a worker restart (what a runner auto-update respawn does): disposes the live core and brings a
	/// fresh one up over the same repo — same workspace id, so it re-reads the persisted per-workspace stores.
	/// </summary>
	public Task RestartAsync() => RestartAsync(static () => {
	});

	/// <summary>
	/// Simulates a worker restart and lets tests mutate persisted state after shutdown, before the fresh core starts.
	/// </summary>
	public Task RestartAsync(Action beforeRestart) => RestartAsync(beforeRestart, _ => { });

	public async Task RestartAsync(Action beforeRestart, Action<TestPlatform> configurePlatform) {
		ArgumentNullException.ThrowIfNull(beforeRestart);
		await Core.DisposeAsync().ConfigureAwait(false);
		beforeRestart();
		await StartCoreAsync(new Workspace.Local(RepoRoot), configurePlatform).ConfigureAwait(false);
	}

	/// <summary>Opens <paramref name="workspace"/> as the app does: another host over the same app-global stores.</summary>
	public Task OpenAsync(Workspace workspace) => OpenAsync(workspace, _ => { });

	/// <summary>Opens <paramref name="workspace"/> on a platform <paramref name="configurePlatform"/> adjusts first.</summary>
	public async Task OpenAsync(Workspace workspace, Action<TestPlatform> configurePlatform) {
		await Core.DisposeAsync().ConfigureAwait(false);
		await StartCoreAsync(workspace, configurePlatform).ConfigureAwait(false);
	}

	private async Task StartCoreAsync(Workspace workspace, Action<TestPlatform> configurePlatform) {
		Bridge = new FakeHostBridge();
		_requestSequence = 0;
		_selectedSlot = string.Empty;
		Platform = new TestPlatform(Bridge);
		configurePlatform(Platform);
		Core = new HostCore(
			Platform,
			_services,
			workspace,
			WorkspaceHttpServerOptions.Native(_temp.Combine("wwwroot")),
			UnavailableWorkspaceWebSocketBridge.Instance,
			Time);
		await Core.StartAsync().ConfigureAwait(false);
		// Only a folder on this computer comes with a session to select.
		if (workspace is Workspace.Local) {
			await ConnectAsync().ConfigureAwait(false);
		}
	}

	/// <summary>App-global stores isolated under <paramref name="tempRoot"/>, with first-run setup already finished.</summary>
	internal static HostServices IsolatedServices(string tempRoot) => IsolatedServices(
		tempRoot,
		new RecordingHttpHandler(),
		Path.Combine(tempRoot, "sources"),
		NoPullRequests(),
		static settings => InferenceComposition.CreateDisabled(settings),
		EmptyAcpAgentCatalog.Instance);

	private static HostServices IsolatedServices(
		string tempRoot,
		RecordingHttpHandler http,
		string credentialsDir,
		IPullRequestProvider pullRequests,
		Func<SettingsStore, IInferenceService> inferenceFor,
		IAcpAgentCatalog acpAgents) {
		string settingsFile = Path.Combine(tempRoot, "settings.toml");
		// Setup is finished, and claude.path names a real file so Claude counts as installed on any machine.
		File.WriteAllText(
			settingsFile,
			$"[claude]\npath = '{Environment.ProcessPath}'\n\n[gettingStarted]\ncompleted = true\n");
		var settings = CoreSettings.CreateStore(settingsFile, enableWatcher: false);
		var registry = CoreCommands.CreateRegistry();
		var keybindings = new KeybindingStore(registry, Path.Combine(tempRoot, "keybindings.json"), enableWatcher: false);
		var themeOverrides = new ThemeOverridesStore(new LocalFileSystem(), Path.Combine(tempRoot, "theme-overrides.json"));
		var claudeSessions = new ClaudeSessionStore(new LocalFileSystem(), Path.Combine(tempRoot, "claude-sessions.json"));
		var agentProviders = new AgentProviderRegistry();
		agentProviders.Register(new ClaudeAgentProvider(settings, claudeSessions));
		agentProviders.Register(new FakeStructuredAgentProvider());
		var agentModels = new AgentModelCatalog(agentProviders);
		var remoteAgents = new RemoteAgentStore(new LocalFileSystem(), Path.Combine(tempRoot, "remote-agents.json"));
		var railState = new RailStateStore(new LocalFileSystem(), Path.Combine(tempRoot, "rail-state.json"));
		var searchState = new SearchStateStore(new LocalFileSystem(), Path.Combine(tempRoot, "search-state.json"));
		// Every connected service runs over the stub handler and a temp store, never the network or the real ~/.weavie.
		var inference = inferenceFor(settings);
		var connected = ConnectedServicesComposition.Create(
			new HttpClient(http), new FileCredentialStore(credentialsDir), settings, inference);
		var workflowRoles = new Weavie.Core.Workflows.WorkflowRoleStore(new LocalFileSystem(), Path.Combine(tempRoot, "workflow-roles.json"));
		return new HostServices {
			Settings = settings,
			Device = DeviceIdentity.LoadOrCreate(Path.Combine(tempRoot, "device.json")),
			CommandRegistry = registry,
			SuggestionRegistry = Weavie.Core.Suggestions.CoreSuggestions.CreateRegistry(),
			Keybindings = keybindings,
			ThemeOverrides = themeOverrides,
			AgentProviders = agentProviders,
			AgentModels = agentModels,
			WorkflowRoles = workflowRoles,
			AgentDefaults = new AgentControlDefaults(workflowRoles),
			AgentConsultation = new AgentConsultation(agentProviders, agentModels),
			Connectors = new Weavie.Core.Connectors.ConnectorCalls(settings, agentProviders, TimeProvider.System),
			AcpAgents = acpAgents,
			AcpSessions = new AcpSessionStore(Path.Combine(tempRoot, "acp-conversations.db")),
			Inference = inference,
			Machines = new RemoteMachines(remoteAgents, null),
			RailState = railState,
			SearchState = searchState,
			ReviewOverviewState = new ReviewOverviewStateStore(new LocalFileSystem(), Path.Combine(tempRoot, "review-overview-state.json")),
			PullRequests = pullRequests,
			ReviewComments = pullRequests as IReviewCommentStore ?? NoPullRequests(),
			PullRequestDiscussion = pullRequests as IPullRequestDiscussion ?? NoPullRequests(),
			Sources = connected.Sources,
			Credentials = connected.Credentials,
			Decisions = connected.Decisions,
			// A fresh, uninstalled buffer — tests never tee Console (that would hijack the xunit console).
			LogBuffer = new LogBuffer(LogBuffer.DefaultCapacity),
			// Private to this host's tempRoot: concurrent TestHosts (and CrashReporterTests) never share a
			// crash-report path, so their hello handshakes can't race each other's file rotation.
			LastCrashFile = Path.Combine(tempRoot, "logs", "last-crash.log"),
			PreviousCrashFile = Path.Combine(tempRoot, "logs", "previous-crash.log"),
			ExitJournalFile = Path.Combine(tempRoot, "logs", "last-exit.log"),
			ScriptProcess = _ => ExitingScriptProcess.Instance,
			DesktopUpdates = Desktop.Updates.NoDesktopUpdates.Instance,
		};
	}

	// IdeIntegration.WriteSettingsFile throws if the hook relay isn't co-located with the app; in a test run the
	// "app" is the test host, so drop a stub next to it (it's never executed — claude is launched through the
	// no-op PTY, which never starts).
	private static void EnsureRelayBinary() {
		string name = OperatingSystem.IsWindows() ? "weavie-hook-relay.exe" : "weavie-hook-relay";
		string path = Path.Combine(AppContext.BaseDirectory, name);
		if (!File.Exists(path)) {
			File.WriteAllText(path, "stub");
		}
	}

	public async ValueTask DisposeAsync() {
		await Core.DisposeAsync().ConfigureAwait(false);
		_services.Dispose();
		_temp.Dispose();
	}
}

/// <summary>A fake bridge, configurable dispatcher, no-op PTYs, and no native UI.</summary>
internal sealed class TestPlatform : IHostPlatform {
	public TestPlatform(IWebTransportHub bridge) : this(bridge, new InlineUiDispatcher()) {
	}

	public TestPlatform(IWebTransportHub bridge, IUiDispatcher dispatcher) {
		ArgumentNullException.ThrowIfNull(dispatcher);
		Bridge = bridge;
		Dispatcher = dispatcher;
		NoopLauncher = new NoopPtyLauncher();
	}

	/// <summary>The typed launcher, so tests can reach the terminals it handed out.</summary>
	public NoopPtyLauncher NoopLauncher { get; }

	public IWebTransportHub Bridge { get; }
	public IUiDispatcher Dispatcher { get; }
	public IPtyLauncher PtyLauncher => NoopLauncher;
	public string ChromePlatform => "web";
	public HostTransport Transport => HostTransport.Local;
	public IReadOnlyList<Workspace> Recents { get; private set; } = [];
	public event Action? RecentsChanged;
	public IShellWindow Window { get; set; } = new FixedShellWindow(WindowChrome.Browser);
	public IShellMenuActions MenuActions { get; set; } = NoopShellMenuActions.Instance;
	public IApplicationMenu ApplicationMenu { get; set; } = NoopApplicationMenu.Instance;
	public IHostDialogs? Dialogs { get; set; }
	public ISystemNotificationChannel Notifications { get; set; } = NoopSystemNotificationChannel.Instance;

	public int ActivationCount { get; private set; }
	public string? LastActivationToken { get; private set; }

	/// <summary>The last text the host wrote to the clipboard (a terminal copy / OSC 52).</summary>
	public string? LastWrittenClipboard { get; private set; }

	/// <summary>The last URL the host was asked to open externally.</summary>
	public string? LastOpenedUrl { get; private set; }

	/// <summary>The text a clipboard read returns (a terminal paste); set by a test.</summary>
	public string ClipboardValue { get; set; } = string.Empty;

	/// <summary>The image a clipboard-image read returns (a claude-pane paste); set by a test. None by default.</summary>
	public ClipboardImage ClipboardImageValue { get; set; } = ClipboardImage.None;

	public int? ClipboardWriteThread { get; private set; }
	public int? ClipboardReadThread { get; private set; }
	public int? ClipboardImageReadThread { get; private set; }
	public int? OpenUrlThread { get; private set; }

	public void SetRecents(params Workspace[] recents) {
		Recents = recents;
		RecentsChanged?.Invoke();
	}

	public void ToggleWindow() {
		if (ToggleWindowThrows) {
			throw new InvalidOperationException("the window is gone");
		}
	}

	public bool ToggleWindowThrows { get; set; }

	public void ActivateWindow(string? activationToken) {
		ActivationCount++;
		LastActivationToken = activationToken;
	}

	public void WriteClipboard(string text) {
		ClipboardWriteThread = Environment.CurrentManagedThreadId;
		LastWrittenClipboard = text;
	}

	public string ReadClipboard() {
		ClipboardReadThread = Environment.CurrentManagedThreadId;
		return ClipboardValue;
	}

	public ClipboardImage ReadClipboardImage() {
		ClipboardImageReadThread = Environment.CurrentManagedThreadId;
		return ClipboardImageValue;
	}

	public void OpenExternalUrl(string url) {
		OpenUrlThread = Environment.CurrentManagedThreadId;
		LastOpenedUrl = url;
	}
}

/// <summary>A launcher whose terminals never spawn — sessions construct fine, but no real claude/shell runs.</summary>
internal sealed class NoopPtyLauncher : IPtyLauncher {
	private readonly Lock _gate = new();
	private readonly List<NoopTerminal> _created = [];
	/// <summary>Every terminal handed out, in creation order — lets a test script one (e.g. its foreground-job flag).</summary>
	public IReadOnlyList<NoopTerminal> Created { get { lock (_gate) return [.. _created]; } }
	public Action<AgentLaunch> Resolving { get; set; } = _ => { };

	public ITerminal CreateTerminal() {
		var terminal = new NoopTerminal();
		lock (_gate) _created.Add(terminal);
		return terminal;
	}

	public PtyLaunch Resolve(AgentLaunch launch) {
		Resolving(launch);
		return new() {
			Command = launch.Command,
			Arguments = launch.Arguments,
			RemoveEnvironment = launch.RemoveEnvironment,
			Environment = launch.Environment,
			HangUpOnStop = launch.HangUpOnStop,
		};
	}
}

/// <summary>An <see cref="ITerminal"/> that does nothing — the child is never actually launched in tests.</summary>
internal sealed class NoopTerminal : ITerminal {
	public event Action<byte[]>? Output;
	public event Action<int>? Exited;

	public bool IsRunning => false;

	/// <summary>Test-scriptable foreground-job flag (the drain gate's shell probe).</summary>
	public bool HasForegroundJob { get; set; }

	/// <summary>How many input writes reached this terminal (asserts the drain input freeze).</summary>
	public int WriteCount { get; private set; }

	/// <summary>Every write's bytes, in order — lets a test assert what was injected (e.g. a bracketed paste).</summary>
	public List<byte[]> Writes { get; } = [];

	/// <summary>Every write concatenated and UTF-8 decoded — for asserting injected text.</summary>
	public string WrittenText => string.Concat(Writes.Select(System.Text.Encoding.UTF8.GetString));

	/// <summary>Simulates the child process exiting.</summary>
	public void Exit(int code) => Exited?.Invoke(code);

	public void Start(TerminalStartInfo startInfo) {
		_ = Output;
		_ = Exited;
	}

	public bool Write(byte[] data) {
		WriteCount++;
		Writes.Add(data);
		return true;
	}

	public void Resize(int columns, int rows) {
		// no PTY to resize
	}

	public void Dispose() {
		// nothing to release
	}
}
