using System.Collections.Concurrent;
using System.Text.Json;
using Weavie.AcpDistribution;
using Weavie.Core;
using Weavie.Core.Agents;
using Weavie.Core.Changes;
using Weavie.Core.Commands;
using Weavie.Core.Configuration;
using Weavie.Core.Editor;
using Weavie.Core.FileSystem;
using Weavie.Core.Sessions;
using Weavie.Core.Workspaces;
using Weavie.Core.Worktrees;
using Weavie.Hosting.Agents;
using Weavie.Hosting.Messaging;
using Xunit;

namespace Weavie.Hosting.Tests;

/// <summary>
/// The loaded-session overlay survives a worker restart. Selection is client-owned and is deliberately absent
/// from both persistence and the host catalog.
/// </summary>
[Collection(TestCollections.HostIntegration)]
public sealed class HostCoreSessionRestoreTests {
	[Fact]
	public async Task LoadedSessionsSurviveRestart_WhileClientSelectionResetsIndependently() {
		await using var host = await TestHost.StartAsync();
		var created = await host.CreateSessionAsync("branch-a");
		AssertAddress(created, host.Session("branch-a"));
		using (var data = JsonDocument.Parse(Assert.IsType<string>(created.DataJson))) {
			Assert.True(data.RootElement.GetProperty("activateSession").GetBoolean());
			Assert.True(data.RootElement.GetProperty("createdSession").GetBoolean());
		}
		Assert.True((await host.CreateSessionAsync("branch-b")).Ok);
		host.SelectSession("branch-a");

		await host.RestartAsync();

		var a = host.CatalogEntry("branch-a");
		var b = host.CatalogEntry("branch-b");
		Assert.True(a.GetProperty("loaded").GetBoolean());
		Assert.True(b.GetProperty("loaded").GetBoolean());
		Assert.False(a.TryGetProperty("active", out _));
		Assert.False(b.TryGetProperty("active", out _));
		Assert.Same(host.WorkspaceSession, host.SelectedSession);
	}

	[Fact]
	public async Task ReopeningAnExistingSession_ActivatesWithoutReportingCreation() {
		await using var host = await TestHost.StartAsync();
		Assert.True((await host.CreateSessionAsync("branch-a")).Ok);
		var rejected = await host.InvokeClientCommandAsync(
			SessionCommands.NewSession,
			new { branch = "branch-a", existing = true, prompt = "Do not discard this" });
		Assert.False(rejected.Ok);
		Assert.Contains("prompt", rejected.Error, StringComparison.OrdinalIgnoreCase);
		var rejectedWorkspace = await host.InvokeClientCommandAsync(
			SessionCommands.NewSession,
			new { branch = host.WorkspaceSession.DisplayLabel, existing = true, prompt = "Keep this too" });
		Assert.False(rejectedWorkspace.Ok);
		Assert.Contains("prompt", rejectedWorkspace.Error, StringComparison.OrdinalIgnoreCase);

		var reopened = await host.HostRequestAsync<JsonElement>(
			"sessions",
			"invoke",
			new {
				id = SessionCommands.NewSession,
				args = new {
					repo = host.RepoRoot,
					branch = "branch-a",
					@base = "main",
					existing = true,
					prompt = "",
					attachments = Array.Empty<object>(),
					agentProviderId = "claude",
				},
			});

		Assert.True(reopened.GetProperty("ok").GetBoolean(), reopened.GetProperty("error").GetString());
		var data = reopened.GetProperty("data");
		Assert.True(data.GetProperty("activateSession").GetBoolean());
		Assert.False(data.TryGetProperty("createdSession", out _));
	}

	[Fact]
	public async Task UnloadedSession_StaysUnloadedAfterRestart() {
		await using var host = await TestHost.StartAsync();
		Assert.True((await host.CreateSessionAsync("branch-a")).Ok);
		Assert.True((await host.UnloadSessionAsync("branch-a")).Ok);

		await host.RestartAsync();

		var a = host.CatalogEntry("branch-a");
		Assert.False(a.GetProperty("loaded").GetBoolean());
		Assert.Same(host.WorkspaceSession, host.SelectedSession);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task CorruptReview_RefusesUntilConfirmed_ThenLoadsWithoutChangingWorktreeOrHints(bool corruptDatabase) {
		await using var host = await TestHost.StartAsync();
		Assert.True((await host.CreateSessionAsync("branch-a")).Ok);
		string id = host.SlotId("branch-a");
		string root = host.Session("branch-a").WorkspaceRoot;
		string review = new SavedReview(root).DirectoryPath;
		string db = Path.Combine(review, "review.db");
		string hints = Path.Combine(review, "hints.db");
		string document = Path.Combine(root, "proposal.txt");
		await File.WriteAllTextAsync(document, "reviewed text");
		await host.RestartAsync(() => {
			if (corruptDatabase) File.WriteAllText(db, "damaged SQLite header");
			else new ReviewPersistence(db).Save(new Dictionary<string, string?> { ["metadata"] = "{}", ["text:orphan"] = "unused" });
		});

		var notice = Assert.Single(host.Bridge.PostedEvents("notifications", "show"),
			message => message.TryGetProperty("key", out var key) && key.GetString() == $"session-restore:{id}");
		Assert.Equal(SessionCommands.LoadSession, notice.GetProperty("action").GetProperty("commandId").GetString());
		byte[] refused = await File.ReadAllBytesAsync(db);
		byte[] savedHints = await File.ReadAllBytesAsync(hints);
		var result = await host.InvokeClientCommandAsync(SessionCommands.LoadSession, new { id });
		Assert.False(result.Ok);
		Assert.Equal(notice.GetProperty("message").GetString(), result.Error);
		Assert.Contains("branch-a", result.Error);
		using var detail = JsonDocument.Parse(Assert.IsType<string>(result.DataJson));
		Assert.Equal(id, detail.RootElement.GetProperty("corruptReviewSlot").GetString());
		Assert.False(host.CatalogEntry("branch-a").GetProperty("loaded").GetBoolean());
		Assert.Equal(refused, await File.ReadAllBytesAsync(db));

		var loaded = await host.InvokeClientCommandAsync(SessionCommands.LoadSession, new { id, clearCorruptReview = true });
		Assert.True(loaded.Ok, loaded.Error);
		AssertAddress(loaded, host.Session("branch-a"));
		Assert.Empty(host.Session("branch-a").Changes.TurnChanges());
		Assert.Equal("reviewed text", await File.ReadAllTextAsync(document));
		Assert.Equal(savedHints, await File.ReadAllBytesAsync(hints));
	}

	[Fact]
	public async Task InaccessibleReviewStorage_DoesNotOfferAReset() {
		await using var host = await TestHost.StartAsync();
		Assert.True((await host.CreateSessionAsync("branch-a")).Ok);
		var session = host.Session("branch-a");
		string database = Path.Combine(new SavedReview(session.WorkspaceRoot).DirectoryPath, "review.db");
		string id = session.SlotId;
		Assert.True((await host.UnloadSessionAsync("branch-a")).Ok);
		File.Move(database, database + ".saved");
		Directory.CreateDirectory(database);

		var refused = await host.InvokeClientCommandAsync(SessionCommands.LoadSession, new { id });
		Assert.False(refused.Ok);
		Assert.Null(refused.DataJson);
		Assert.False((await host.InvokeClientCommandAsync(SessionCommands.LoadSession, new { id, clearCorruptReview = true })).Ok);
		Assert.True(Directory.Exists(database));
	}

	[Fact]
	public async Task ConfirmedRetry_PreservesAReviewRepairedWhileTheQuestionWasOpen() {
		await using var host = await TestHost.StartAsync();
		Assert.True((await host.CreateSessionAsync("branch-a")).Ok);
		var session = host.Session("branch-a");
		string id = session.SlotId;
		string file = Path.Combine(session.WorkspaceRoot, "proposal.txt");
		session.Changes.CaptureBaseline(file);
		await File.WriteAllTextAsync(file, "pending proposal");
		session.Changes.RecordChange(file);
		Assert.True((await host.UnloadSessionAsync("branch-a")).Ok);
		var db = new ReviewPersistence(Path.Combine(new SavedReview(session.WorkspaceRoot).DirectoryPath, "review.db"));
		db.Save(new Dictionary<string, string?> { ["text:orphan"] = "unused" });
		Assert.False((await host.InvokeClientCommandAsync(SessionCommands.LoadSession, new { id })).Ok);
		db.Save(new Dictionary<string, string?> { ["text:orphan"] = null });

		var loaded = await host.InvokeClientCommandAsync(SessionCommands.LoadSession, new { id, clearCorruptReview = true });
		Assert.True(loaded.Ok, loaded.Error);
		Assert.Equal("pending proposal", Assert.Single(host.Session("branch-a").Changes.TurnChanges()).CurrentText);
	}

	[Fact]
	public async Task LoadReturnsTheExactLiveAddressWhetherTheSessionWasDormantOrAlreadyLoaded() {
		await using var host = await TestHost.StartAsync();
		Assert.True((await host.CreateSessionAsync("branch-a")).Ok);
		host.SelectWorkspaceSession();

		var alreadyLoaded = await host.InvokeClientCommandAsync(
			SessionCommands.LoadSession,
			new { id = host.SlotId("branch-a") });
		AssertAddress(alreadyLoaded, host.Session("branch-a"));

		Assert.True((await host.UnloadSessionAsync("branch-a")).Ok);
		var loaded = await host.InvokeClientCommandAsync(
			SessionCommands.LoadSession,
			new { id = host.SlotId("branch-a") });
		AssertAddress(loaded, host.Session("branch-a"));
	}

	[Fact]
	public async Task SelectedSessionCanReplyBeforeUnloadingItsOwnMessageBus() {
		var dispatcherErrors = new ConcurrentQueue<Exception>();
		await using var host = TestHost.CreateUnstarted(new SerialUiDispatcher(dispatcherErrors.Enqueue));
		await host.Core.StartAsync();
		await host.ConnectAsync();
		Assert.True((await host.CreateSessionAsync("branch-a")).Ok);

		var result = await host.InvokeClientCommandAsync(
			SessionCommands.UnloadSession,
			new { });

		Assert.True(result.Ok, result.Error);
		host.SelectWorkspaceSession();
		await Wait.ForAsync<bool>(() =>
			host.CatalogEntry("branch-a").GetProperty("loaded").GetBoolean()
				? null
				: true);
		Assert.Null(host.Core.SessionForTest("branch-a"));
		Assert.False(host.CatalogEntry("branch-a").GetProperty("loaded").GetBoolean());
		Assert.Empty(dispatcherErrors);
		Assert.Empty(host.UiDispatchFailures);
	}

	[Fact]
	public async Task UnknownSessionBaseIsRejectedInsteadOfImplicitlyUsingTheInvokingSession() {
		await using var host = await TestHost.StartAsync();

		var result = await host.CreateSessionAsync(new NewSessionRequest {
			Branch = "ambiguous-base",
			Base = "current",
		});

		Assert.False(result.Ok);
		Assert.Contains("Unknown session base", result.Error, StringComparison.Ordinal);
		Assert.Null(host.Core.SessionForTest("ambiguous-base"));
	}

	[Fact]
	public async Task StructuredSession_RestoresAsStructuredAfterRestart() {
		await using var host = await TestHost.StartAsync();
		var result = await host.CreateSessionAsync(new NewSessionRequest {
			Branch = "structured-branch",
			Base = "main",
			AgentProviderId = "structured",
		});
		Assert.True(result.Ok);

		await host.RestartAsync();

		var session = host.CatalogEntry("structured-branch");
		Assert.Equal("structured", session.GetProperty("providerId").GetString());
		Assert.Equal("structured", session.GetProperty("agentSurface").GetString());
		Assert.Equal(2, session.GetProperty("agentInputProtocol").GetInt32());
		Assert.True(session.GetProperty("loaded").GetBoolean());
		Assert.False(session.TryGetProperty("active", out _));
	}

	[Fact]
	public async Task ReferencedAcpProviderCannotBeRemovedAndStillRestores() {
		var catalog = new RecordingAcpCatalog();
		await using var host = await TestHost.StartAsync(catalog);
		var result = await host.CreateSessionAsync(new NewSessionRequest {
			Branch = "structured-branch",
			Base = "main",
			AgentProviderId = "structured",
		});
		Assert.True(result.Ok);

		var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
			host.HostRequestAsync<JsonElement>("acpRegistry", "remove", new { id = "structured" }));

		Assert.Contains("still referenced", error.Message, StringComparison.Ordinal);
		Assert.Empty(catalog.Removed);
		await host.RestartAsync();
		Assert.Equal("structured", host.CatalogEntry("structured-branch")
			.GetProperty("providerId").GetString());
	}

	[Fact]
	public async Task DefaultInferenceProviderCannotBeRemoved() {
		var catalog = new RecordingAcpCatalog();
		await using var host = await TestHost.StartAsync(catalog);
		host.Settings.Set(
			InferenceSettings.DefaultProvider,
			JsonSerializer.SerializeToElement("structured"));

		var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
			host.HostRequestAsync<JsonElement>("acpRegistry", "remove", new { id = "structured" }));

		Assert.Contains("still referenced", error.Message, StringComparison.Ordinal);
		Assert.Empty(catalog.Removed);
	}

	[Fact]
	public async Task ReferencedCustomAcpProviderCannotBeRemovedByReload() {
		var catalog = new RecordingAcpCatalog {
			LaunchSpecs = [AcpLaunch("structured")],
			ReloadSpecs = [],
		};
		await using var host = await TestHost.StartAsync(catalog);
		var result = await host.CreateSessionAsync(new NewSessionRequest {
			Branch = "structured-branch",
			Base = "main",
			AgentProviderId = "structured",
		});
		Assert.True(result.Ok);

		var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
			host.HostRequestAsync<JsonElement>("acpRegistry", "reload", new { }));

		Assert.Contains("still referenced", error.Message, StringComparison.Ordinal);
		Assert.Equal("structured", Assert.Single(catalog.LaunchSpecs).Id);
	}

	[Fact]
	public async Task ReferencedBrokenAcpProviderCannotBeRemovedByReload() {
		var catalog = new RecordingAcpCatalog {
			BrokenAgents = [Broken("structured")],
			ReloadSpecs = [],
		};
		await using var host = await TestHost.StartAsync(catalog);
		host.Settings.Set(AgentSettings.DefaultProvider, JsonSerializer.SerializeToElement("structured"));

		var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
			host.HostRequestAsync<JsonElement>("acpRegistry", "reload", new { }));

		Assert.Contains("still referenced", error.Message, StringComparison.Ordinal);
		Assert.Equal("structured", Assert.Single(catalog.BrokenAgents).Id);
	}

	[Fact]
	public void BrokenInstallCannotTakeTheReservedClaudeId() {
		using var root = new TempDirectory("weavie-broken-acp");
		var providers = Providers(root, new RecordingAcpCatalog { BrokenAgents = [Broken("claude")] });

		Assert.False(providers.FindInfo("acp-config")?.Available);
		Assert.True(providers.FindInfo("claude")?.Available);
	}

	[Fact]
	public void BrokenInstallStaysUnavailableUnderItsIdUntilReinstalled() {
		var catalog = new RecordingAcpCatalog { BrokenAgents = [Broken("claude-acp")] };
		using var root = new TempDirectory("weavie-broken-acp");
		var providers = Providers(root, catalog);

		var broken = providers.FindInfo("claude-acp");
		Assert.False(broken?.Available);
		Assert.Equal("Claude Agent", broken?.Name);
		Assert.Contains("older Weavie", broken?.UnavailableReason, StringComparison.Ordinal);
		Assert.Contains("Reinstall or remove it from Manage ACP Agents", broken?.UnavailableReason, StringComparison.Ordinal);

		catalog.Reinstall(AcpLaunch("claude-acp"));

		Assert.True(providers.FindInfo("claude-acp")?.Available);
	}

	private static AgentProviderRegistry Providers(TempDirectory root, RecordingAcpCatalog catalog) =>
		AgentProviderComposition.Create(
			CoreSettings.CreateStore(root.Combine("settings.toml"), enableWatcher: false),
			new ClaudeSessionStore(new InMemoryFileSystem(), root.Combine("claude-sessions.json")),
			catalog,
			new AcpSessionStore(root.Combine("acp-conversations.db")),
			TestAgentDefaults.At(root.Path));

	private static AcpBrokenAgent Broken(string id) => new() {
		Id = id,
		Name = "Claude Agent",
		Distribution = "npx",
		Reason = "This npx install is from an older Weavie and can't be launched.",
	};

	private static AcpLaunchSpec AcpLaunch(string id) => new() {
		Id = id,
		Name = id,
		Version = null,
		Command = id,
		Arguments = [],
		Environment = new Dictionary<string, string>(StringComparer.Ordinal),
		Distribution = "custom",
	};

	[Fact]
	public async Task StructuredWorktree_RestoresProvider_WhenSessionOverlayIsMissing() {
		await using var host = await TestHost.StartAsync();
		var result = await host.CreateSessionAsync(new NewSessionRequest {
			Branch = "structured-branch",
			Base = "main",
			AgentProviderId = "structured",
		});
		Assert.True(result.Ok);
		string overlay = WeaviePaths.WorkspaceSessionsFile(WorkspaceId.ForPath(host.RepoRoot));

		await host.RestartAsync(() => File.WriteAllText(overlay, """{"version":3,"sessions":[]}"""));

		var session = host.CatalogEntry("structured-branch");
		Assert.Equal("structured", session.GetProperty("providerId").GetString());
		Assert.False(session.GetProperty("loaded").GetBoolean());
	}

	[Fact]
	public async Task DormantUnknownProvider_DoesNotHideWorkspaceSession() {
		await using var host = await TestHost.StartAsync();
		Assert.True((await host.CreateSessionAsync("branch-a")).Ok);
		Assert.True((await host.UnloadSessionAsync("branch-a")).Ok);
		var registry = new WorktreeRegistry(
			new LocalFileSystem(),
			WeaviePaths.WorkspaceWorktreesFile(WorkspaceId.ForPath(host.RepoRoot)));
		var record = Assert.IsType<WorktreeRecord>(registry.FindByBranch("branch-a"));
		registry.Add(record with { AgentProviderId = "removed-provider" });

		await host.RestartAsync();

		Assert.Same(host.WorkspaceSession, host.SelectedSession);
		var stale = host.CatalogEntry("branch-a");
		Assert.Equal("removed-provider", stale.GetProperty("providerId").GetString());
		Assert.Equal("unavailable", stale.GetProperty("agentSurface").GetString());
		Assert.False(stale.GetProperty("loaded").GetBoolean());
	}

	[Fact]
	public async Task LoadedSessionWhoseProviderIsGone_StaysDormantInsteadOfFailingTheHostStart() {
		await using var host = await TestHost.StartAsync();
		Assert.True((await host.CreateSessionAsync(new NewSessionRequest {
			Branch = "structured-branch",
			Base = "main",
			AgentProviderId = "structured",
		})).Ok);
		var registry = new WorktreeRegistry(
			new LocalFileSystem(),
			WeaviePaths.WorkspaceWorktreesFile(WorkspaceId.ForPath(host.RepoRoot)));

		// The provider a LOADED session was created with is gone by the next start (an ACP agent since removed).
		await host.RestartAsync(() => registry.Add(
			Assert.IsType<WorktreeRecord>(registry.FindByBranch("structured-branch"))
				with { AgentProviderId = "removed-provider" }));

		var stale = host.CatalogEntry("structured-branch");
		Assert.False(stale.GetProperty("loaded").GetBoolean());
		Assert.Same(host.WorkspaceSession, host.SelectedSession);
		Assert.Contains(
			host.Bridge.PostedEvents("notifications", "show"),
			notification => notification.GetProperty("message").GetString()!
				.Contains("removed-provider", StringComparison.Ordinal));
	}

	[Fact]
	public async Task DefaultProviderThatIsGone_StillOpensTheWorkspaceSession() {
		// The standing default names a provider that no longer exists; the workspace must still open — its own
		// session is the one place the user has no way to pick a different agent first.
		await using var host = TestHost.CreateUnstarted();
		host.Settings.Set(AgentSettings.DefaultProvider, JsonSerializer.SerializeToElement("removed-provider"));

		await host.Core.StartAsync();
		await host.ConnectAsync();

		var workspace = host.CatalogEntry(host.WorkspaceSession.DisplayLabel);
		Assert.Equal("claude", workspace.GetProperty("providerId").GetString());
		Assert.Contains(
			host.Bridge.PostedEvents("notifications", "show"),
			notification => notification.GetProperty("message").GetString()!
				.Contains("removed-provider", StringComparison.Ordinal));
	}

	[Fact]
	public async Task StaleOverlayNamingAMissingSlot_IsSkipped() {
		await using var host = await TestHost.StartAsync();

		// An overlay naming a session whose worktree no longer reconciles (removed out-of-band). Restore must skip
		// it — the live git set wins over the stored overlay — and leave the workspace session active.
		string overlay = WeaviePaths.WorkspaceSessionsFile(WorkspaceId.ForPath(host.RepoRoot));
		Directory.CreateDirectory(Path.GetDirectoryName(overlay)!);
		File.WriteAllText(overlay,
			"""{"version":3,"sessions":[{"id":"ghost","label":"ghost","worktreePath":"/gone","managedCheckout":true,"loaded":true,"agentProviderId":"claude","editorSession":{"active":null,"open":[]}}]}""");

		await host.RestartAsync();

		Assert.Same(host.WorkspaceSession, host.SelectedSession);
		Assert.DoesNotContain("ghost", host.SessionLabels);
	}

	[Fact]
	public async Task BranchList_IncludesSurfacedSessionBranches_ForSwitching() {
		await using var host = await TestHost.StartAsync();
		Assert.True((await host.CreateSessionAsync("branch-a")).Ok);
		host.Bridge.Clear();

		var choices = await host.HostRequestAsync<JsonElement>("git", "branches", new { });

		Assert.Contains(choices.GetProperty("branches").EnumerateArray(), branch => branch.GetString() == "branch-a");
	}

	[Fact]
	public async Task FileOpenedWithNoPageIsPresentInTheReconnectSnapshot() {
		await using var host = await TestHost.StartAsync(_ => { }, sendReady: false);
		string path = Path.Combine(host.RepoRoot, "readme.txt");

		await host.WorkspaceSession.FileOpener.OpenAsync(
			path,
			line: 1,
			preview: false,
			scratch: false,
			EditorOpenIntent.Navigation);
		host.Bridge.Clear();
		await host.ConnectAsync();

		var restore = host.Bridge.LastEvent(host.WorkspaceSession.Address, "editor", "restore");
		Assert.True(restore.HasValue);
		Assert.Contains(
			restore!.Value.GetProperty("session").GetProperty("open").EnumerateArray(),
			entry => entry.GetProperty("path").GetString() == path);
	}

	[Fact]
	public async Task EverySessionRestoresItsOwnEditorState() {
		await using var host = await TestHost.StartAsync();
		Assert.True((await host.CreateSessionAsync("branch-a")).Ok);
		string workspaceFile = Path.Combine(host.RepoRoot, "readme.txt");
		var branch = host.Session("branch-a");
		string branchFile = Path.Combine(branch.WorkspaceRoot, "readme.txt");
		host.SelectWorkspaceSession();
		host.SessionEvent(host.WorkspaceSession, "editor", "sessionChanged", new {
			session = new { active = workspaceFile, open = new[] { new { path = workspaceFile } } },
		});
		host.SelectSession("branch-a");
		host.SessionEvent(branch, "editor", "sessionChanged", new {
			session = new { active = branchFile, open = new[] { new { path = branchFile } } },
		});

		await host.RestartAsync();

		Assert.Equal(workspaceFile, RestoredActive(host, host.WorkspaceSession));
		Assert.Equal(branchFile, RestoredActive(host, host.Session("branch-a")));
	}

	[Fact]
	public async Task DormantSessionEditorStateSurvivesConsecutiveRestarts() {
		await using var host = await TestHost.StartAsync();
		Assert.True((await host.CreateSessionAsync("branch-a")).Ok);
		var branch = host.Session("branch-a");
		string branchFile = Path.Combine(branch.WorkspaceRoot, "readme.txt");
		host.SessionEvent(branch, "editor", "sessionChanged", new {
			session = new { active = branchFile, open = new[] { new { path = branchFile } } },
		});
		Assert.True((await host.UnloadSessionAsync("branch-a")).Ok);

		await host.RestartAsync();
		await host.RestartAsync();
		Assert.True((await host.InvokeClientCommandAsync(
			SessionCommands.LoadSession,
			new { id = host.SlotId("branch-a") })).Ok);

		Assert.Equal(branchFile, RestoredActive(host, host.Session("branch-a")));
	}

	[Fact]
	public async Task SessionSync_ReplaysOnlyToTheRequestingPage() {
		await using var host = await TestHost.StartAsync();
		var requester = new WebPeer("reconnecting-page");
		const string requestId = "reconnect-sync";
		host.WorkspaceSession.State.Set("syncProbe", "state", "snapshot", TestJson.Default.ValueProbe, new ValueProbe(7));
		host.Bridge.Clear();

		host.Bridge.Receive(
			requester,
			MessageEnvelope.SessionRequest(
				host.WorkspaceSession.Address,
				requestId,
				"lifecycle",
				"sync",
				JsonSerializer.SerializeToElement(new { })).ToJson());

		await Wait.UntilAsync(() => host.Bridge.Sent.Any(message =>
			MessageEnvelope.TryParse(message.Json, out var envelope)
			&& envelope is {
				Kind: MessageKind.Event,
				Feature: "syncProbe",
				Name: "snapshot",
			}));

		var (replayPeer, _) = Assert.Single(host.Bridge.Sent, message =>
			MessageEnvelope.TryParse(message.Json, out var envelope)
			&& envelope is {
				Kind: MessageKind.Event,
				Feature: "syncProbe",
				Name: "snapshot",
			});
		Assert.Equal(requester, replayPeer);
		Assert.DoesNotContain(host.Bridge.Broadcasts, json =>
			MessageEnvelope.TryParse(json, out var envelope)
			&& envelope is {
				Kind: MessageKind.Event,
				Feature: "syncProbe",
				Name: "snapshot",
			});
	}

	private static void AssertAddress(CommandResult result, HostSession session) {
		Assert.True(result.Ok, result.Error);
		using var data = JsonDocument.Parse(Assert.IsType<string>(result.DataJson));
		var address = data.RootElement.GetProperty("address");
		Assert.Equal(session.SlotId, address.GetProperty("slot").GetString());
		Assert.Equal(session.Incarnation, address.GetProperty("incarnation").GetString());
		Assert.False(address.TryGetProperty("Slot", out _));
	}

	private static string? RestoredActive(TestHost host, HostSession session) =>
		host.Bridge.LastEvent(session.Address, "editor", "restore")?.GetProperty("session")
			.GetProperty("active").GetString();
}

internal sealed class RecordingAcpCatalog : IAcpAgentCatalog {
	public event Action? Changed;
	public List<string> Removed { get; } = [];
	public IReadOnlyList<AcpLaunchSpec> LaunchSpecs { get; set; } = [];
	public IReadOnlyList<AcpBrokenAgent> BrokenAgents { get; set; } = [];
	public IReadOnlySet<string> ProviderIds =>
		LaunchSpecs.Select(agent => agent.Id).Concat(BrokenAgents.Select(agent => agent.Id)).ToHashSet();
	public IReadOnlyList<AcpLaunchSpec> ReloadSpecs { get; init; } = [];
	public Task<IReadOnlyList<AcpRegistryAgent>> ListRegistryAsync(CancellationToken ct) =>
		Task.FromResult<IReadOnlyList<AcpRegistryAgent>>([]);
	public Task InstallAsync(
		string id,
		string distribution,
		Func<AcpLaunchSpec, CancellationToken, Task> verify,
		CancellationToken ct) =>
		Task.CompletedTask;
	public void Remove(string id) {
		Removed.Add(id);
		Changed?.Invoke();
	}
	public void Reload(Action<IReadOnlySet<string>> validate) {
		validate(ReloadSpecs.Select(agent => agent.Id).ToHashSet());
		LaunchSpecs = ReloadSpecs;
		BrokenAgents = [];
		Changed?.Invoke();
	}
	public void Reinstall(AcpLaunchSpec launch) {
		BrokenAgents = [.. BrokenAgents.Where(agent => agent.Id != launch.Id)];
		LaunchSpecs = [.. LaunchSpecs, launch];
		Changed?.Invoke();
	}
}
