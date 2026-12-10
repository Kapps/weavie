using System.Text.Json;
using Weavie.Core;
using Weavie.Core.Agents;
using Weavie.Core.Commands;
using Weavie.Core.Configuration;
using Weavie.Core.FileSystem;
using Weavie.Core.Scripts;
using Weavie.Core.Sessions;
using Weavie.Core.Workspaces;
using Weavie.Scripts;
using Xunit;
using static Weavie.Hosting.Tests.HostCoreWorkflowTests;

namespace Weavie.Hosting.Tests;

// A session's armed scripts: wakes reach the agent as one turn when it is free, the scripts publish their rows, and the
// session's lifecycle pauses, ends or forgets them. ExitingScriptProcess ends each run with the code its text names.
[Collection(TestCollections.HostIntegration)]
public sealed class HostCoreScriptTests {
	[Fact]
	public async Task WakesHeldWhileWorkingArriveAsOneScriptTurnOnIdle() {
		await using var host = await TestHost.StartAsync();
		var session = await StartAsync(host, "wakes");
		session.Status.Observe(new AgentPromptSubmitted(null, "busy"));

		await ArmAsync(session, "ci", "exit 2", null);
		await Eventually(() => Saved(session).PendingWakes.Count == 1);
		await ArmAsync(session, "deploy", "exit 3", null);
		await Eventually(() => Saved(session).PendingWakes.Count == 2);
		Assert.Empty(ScriptTurns(host, session));

		session.Status.Observe(new AgentTurnStopped(false));

		await Eventually(() => ScriptTurns(host, session).Count == 1);
		var turn = Assert.Single(ScriptTurns(host, session));
		Assert.Equal("""{"kind":"script","names":["ci","deploy"]}""", turn.GetProperty("origin").GetRawText());
		string text = turn.GetProperty("text").GetString()!;
		Assert.StartsWith("[ci]\nScript 'ci' failed: exit 2", text, StringComparison.Ordinal);
		Assert.Contains("\n\n[deploy]\nScript 'deploy' failed: exit 3", text, StringComparison.Ordinal);
		await Eventually(() => Saved(session).PendingWakes.Count == 0);
	}

	[Fact]
	public async Task SavedWakesSurviveUnloadAndArriveOnLoad() {
		await using var host = await TestHost.StartAsync();
		var session = await StartAsync(host, "reload");
		session.Status.Observe(new AgentPromptSubmitted(null, "busy"));
		await ArmAsync(session, "ci", "exit 1", null);
		await Eventually(() => Saved(session).PendingWakes.Count == 1);

		Assert.True((await host.UnloadSessionAsync("reload")).Ok);
		Assert.Single(SavedAt(session.WorkspaceRoot).PendingWakes);
		Assert.True((await host.InvokeClientCommandAsync(SessionCommands.LoadSession, new { id = host.SlotId("reload") })).Ok);
		await Eventually(() => host.Core.SessionForTest("reload") is not null);
		var reloaded = host.Session("reload");

		await Eventually(() => ScriptTurns(host, reloaded).Count == 1);
		Assert.Contains("Script 'ci' failed: exit 1", ScriptTurns(host, reloaded)[0].GetProperty("text").GetString(), StringComparison.Ordinal);
	}

	[Fact]
	public async Task ALiveScriptRestsTheSessionOnWatchingAndHoldsNoDrain() {
		await using var host = await TestHost.StartAsync();
		var session = await StartAsync(host, "idle");
		var script = await ArmAsync(session, "poll", "exit 0", 60);
		await Eventually(() => Script(session, script.Id) is { State: ScriptState.Armed, Runs.Count: 1 });

		Assert.Equal(SessionStatus.Watching, session.Status.Status);
		bool exited = false;
		host.Core.BeginDrain(() => exited = true, manual: false);
		Assert.True(exited);
		Assert.Equal(ScriptState.Armed, Assert.Single(Saved(session).Scripts).State);
	}

	[Fact]
	public async Task StoppingTheLastLiveScriptReturnsTheSessionToIdle() {
		await using var host = await TestHost.StartAsync();
		var session = await StartAsync(host, "idle");
		var script = await ArmAsync(session, "poll", "exit 0", 60);
		await Eventually(() => session.Status.Status == SessionStatus.Watching);

		Assert.True(await session.Scripts.StopAsync(script.Id, CancellationToken.None));
		Assert.Equal(SessionStatus.Idle, session.Status.Status);
	}

	[Fact]
	public async Task AnOpenStageReadsWatchingWhileAScriptIsLive() {
		await using var host = await HostCoreWorkflowTests.StartAsync(new DecisionStub("yes", 0.9));
		var session = await StartAsync(host, "watch");
		Assert.True((await host.InvokeCommandAsync("watch", CoreCommands.WorkflowRun, new { workflow = "flow" }, CancellationToken.None)).Ok);
		await WaitForEchoAsync(host, session, "write the draft");
		session.Status.Observe(new AgentPromptSubmitted(null, "write the draft"));
		session.Status.Observe(new AgentTurnStopped(false));
		await WaitForRunLineAsync(host, session, line => line?.GetProperty("state").GetString() == "waitingOnYou");

		var script = await ArmAsync(session, "poll", "exit 0", 60);
		await WaitForRunLineAsync(host, session, line => line?.GetProperty("state").GetString() == "watching");
		Assert.Equal(SessionStatus.Watching, session.Status.Status);

		Assert.True(await session.Scripts.StopAsync(script.Id, CancellationToken.None));
		await WaitForRunLineAsync(host, session, line => line?.GetProperty("state").GetString() == "waitingOnYou");
	}

	[Fact]
	public async Task UnloadRefusesListingLiveScriptsThenPausesThemWhenAsked() {
		await using var host = await TestHost.StartAsync();
		var session = await StartAsync(host, "paused");
		var script = await ArmAsync(session, "poll", "exit 0", 60);
		await Eventually(() => Script(session, script.Id) is { State: ScriptState.Armed, Runs.Count: 1 });

		var refused = await host.InvokeCommandAsync(session.SlotId, SessionCommands.UnloadSession, new { id = session.SlotId }, CancellationToken.None);

		Assert.False(refused.Ok);
		var data = JsonDocument.Parse(refused.DataJson!).RootElement;
		Assert.Equal(session.Incarnation, data.GetProperty("session").GetProperty("incarnation").GetString());
		Assert.Equal("""[{"name":"poll","everySeconds":60}]""", data.GetProperty("scripts").GetRawText());
		Assert.True((await host.InvokeCommandAsync(session.SlotId, SessionCommands.UnloadSession,
			new { id = session.SlotId, pauseScripts = true }, CancellationToken.None)).Ok);
		await Eventually(() => host.Core.SessionForTest("paused") is null);
		Assert.Equal(ScriptState.Armed, Assert.Single(SavedAt(session.WorkspaceRoot).Scripts).State);
	}

	[Fact]
	public async Task ClearEndsEveryScriptAndSaysWhich() {
		await using var host = await TestHost.StartAsync();
		var session = await StartAsync(host, "cleared");
		await ArmAsync(session, "poll", "exit 0", 60);

		Assert.True((await host.InvokeCommandAsync(session.SlotId, CoreCommands.ClearAgentConversation, new { }, CancellationToken.None)).Ok);

		await Eventually(() => session.Scripts.Snapshot().Count == 0);
		await Eventually(() => Pane(host, session).Any(message =>
			message.GetProperty("type").GetString() == "notice"
			&& message.GetProperty("text").GetString() == "Ended scripts 'poll': the conversation was cleared."));
	}

	[Fact]
	public async Task RewindEndsOnlyScriptsArmedFromTheCutTurnAndClearEndsTheRest() {
		using var state = new TempDirectory("weavie-script-rewind");
		await using var host = await TestHost.StartAsync();
		host.RegisterFakeAcp("fake-acp", "model-effort", state.Path);
		Assert.True((await host.CreateSessionAsync(new NewSessionRequest { Branch = "rewound", Base = "main", AgentProviderId = "fake-acp" })).Ok);
		var session = host.Session("rewound");
		await Eventually(() => session.Agent.Controls!.ControlState.Ready);
		await TurnAsync(host, session, "alpha", "1");
		var early = await ArmAsync(session, "early", "exit 0", 60);
		await TurnAsync(host, session, "bravo", "2");
		var late = await ArmAsync(session, "late", "exit 0", 60);

		await session.Agent.Rewind!.RewindBeforeAsync("2");

		await Eventually(() => Script(session, late.Id).State == ScriptState.Stopped);
		Assert.True(Script(session, early.Id).Live);
		session.StartNewAgentConversation();
		await Eventually(() => session.Scripts.Snapshot().Count == 0);
	}

	[Fact]
	public async Task DeletingTheSessionForgetsItsScriptsAndTheirCopies() {
		await using var host = await TestHost.StartAsync();
		var session = await StartAsync(host, "deleted");
		await ArmAsync(session, "poll", "exit 0", 60);
		string entry = Path.Combine(WeaviePaths.RepositoryScriptsDir(session.WorkspaceRoot), "noop");
		Directory.CreateDirectory(entry);
		File.WriteAllText(Path.Combine(entry, "SCRIPT.md"), "---\ndescription: d\nrun: exit 0\ninterval: 60\ntimeLimitSeconds: 30\n---\n");
		var fromLibrary = await session.Scripts.ArmFromLibraryAsync(
			new LibraryScriptArming("noop", "noop", new Dictionary<string, string>(), null, null, null), CancellationToken.None);
		string saved = SavedPath(session.WorkspaceRoot);
		Assert.True(File.Exists(saved));
		Assert.True(Directory.Exists(session.Scripts.CopyFolder(fromLibrary)));

		Assert.True((await host.InvokeCommandAsync(host.WorkspaceSession.SlotId, SessionCommands.DeleteSession,
			new { id = session.SlotId, force = true, reason = "done" }, CancellationToken.None)).Ok);

		Assert.False(File.Exists(saved));
		Assert.False(Directory.Exists(WeaviePaths.WorkspaceScriptCopiesDir(WorkspaceId.ForPath(session.WorkspaceRoot))));
	}

	[Fact]
	public async Task StopCommandStopsTheScriptAndRefusesOneNotRunning() {
		await using var host = await TestHost.StartAsync();
		var session = await StartAsync(host, "stopped");
		var script = await ArmAsync(session, "poll", "exit 0", 60);

		Assert.True((await host.InvokeCommandAsync(session.SlotId, CoreCommands.StopScript, new { id = script.Id }, CancellationToken.None)).Ok);

		Assert.Equal(ScriptState.Stopped, Script(session, script.Id).State);
		var refused = await host.InvokeCommandAsync(session.SlotId, CoreCommands.StopScript, new { id = script.Id }, CancellationToken.None);
		Assert.Equal((false, $"No live script has id '{script.Id}'."), (refused.Ok, refused.Error));
	}

	[Fact]
	public async Task ARefusedUnloadLeavesArmingOpen_AndAnUnloadThatDoesNotHappenReopensIt() {
		await using var host = await TestHost.StartAsync();
		var session = await StartAsync(host, "reopened");
		await ArmAsync(session, "poll", "exit 0", 60);

		Assert.False((await host.InvokeCommandAsync(session.SlotId, SessionCommands.UnloadSession, new { id = session.SlotId }, CancellationToken.None)).Ok);

		await ArmAsync(session, "more", "exit 0", 60);
	}

	[Fact]
	public async Task ListIsPublishedOnChangeAndReplayedOnSyncAndDetailHoldsTheRuns() {
		await using var host = await TestHost.StartAsync();
		var session = await StartAsync(host, "listed");
		var script = await ArmAsync(session, "poll", "exit 0", 60);
		await Eventually(() => List(host, session) is [{ } row] && row.GetProperty("state").GetString() == "armed"
			&& row.GetProperty("lastRunAtMs").ValueKind == JsonValueKind.Number);
		var published = List(host, session).Single();
		Assert.Equal((script.Id, "poll", 60L, 60L), (published.GetProperty("id").GetString(), published.GetProperty("name").GetString(),
			published.GetProperty("everySeconds").GetInt64(), published.GetProperty("timeLimitSeconds").GetInt64()));
		int before = host.Bridge.PostedEvents(session.Address, "scripts", "list").Count;

		await host.SessionRequestAsync<JsonElement>(session, "lifecycle", "sync", new { });

		Assert.True(host.Bridge.PostedEvents(session.Address, "scripts", "list").Count > before);
		Assert.Equal(published.GetRawText(), List(host, session).Single().GetRawText());
		var detail = await host.SessionRequestAsync<JsonElement>(session, "scripts", "detail", new { id = script.Id });
		Assert.Equal("exit 0", detail.GetProperty("script").GetString());
		var run = Assert.Single(detail.GetProperty("runs").EnumerateArray());
		Assert.Equal((0, "succeeded"), (run.GetProperty("exitCode").GetInt32(), run.GetProperty("outcome").GetString()));
	}

	[Fact]
	public async Task ALibraryScriptsRowNamesItsEntry_AndItsDetailCarriesTheSourceParametersAndCopiedFiles() {
		await using var host = await TestHost.StartAsync();
		var session = await StartAsync(host, "library");
		string entry = Path.Combine(WeaviePaths.RepositoryScriptsDir(session.WorkspaceRoot), "watch-pr");
		Directory.CreateDirectory(Path.Combine(entry, "lib"));
		File.WriteAllText(Path.Combine(entry, "SCRIPT.md"),
			"---\ndescription: Watch a PR.\nrun: exit 0\ninterval: 60\ntimeLimitSeconds: 30\nparameters:\n  pr:\n    description: The PR.\n---\n");
		File.WriteAllText(Path.Combine(entry, "lib", "gh.py"), "");
		var script = await session.Scripts.ArmFromLibraryAsync(
			new LibraryScriptArming("pr-12", "watch-pr", new Dictionary<string, string> { ["pr"] = "12" }, null, null, null), CancellationToken.None);

		await Eventually(() => List(host, session) is [{ } row] && row.GetProperty("library").GetString() == "watch-pr");
		var detail = await host.SessionRequestAsync<JsonElement>(session, "scripts", "detail", new { id = script.Id });

		var library = detail.GetProperty("library");
		Assert.Equal(("watch-pr", "repository"), (library.GetProperty("entry").GetString(), library.GetProperty("scope").GetString()));
		Assert.False(library.TryGetProperty("path", out _));
		Assert.Equal("""[{"name":"pr","value":"12"}]""", library.GetProperty("parameters").GetRawText());
		string copy = session.Scripts.CopyFolder(script);
		Assert.Equal(
			[("SCRIPT.md", Path.Combine(copy, "SCRIPT.md")), ("lib/gh.py", Path.Combine(copy, "lib/gh.py"))],
			library.GetProperty("files").EnumerateArray().Select(file => (file.GetProperty("name").GetString(), file.GetProperty("path").GetString())));
		Assert.All(library.GetProperty("files").EnumerateArray(), file => Assert.True(File.Exists(file.GetProperty("path").GetString())));
	}

	[Fact]
	public async Task TheSessionsLibraryListsEachEntryWithItsHeaderPath() {
		await using var host = await TestHost.StartAsync();
		var session = await StartAsync(host, "listing");
		string repository = WeaviePaths.RepositoryScriptsDir(session.WorkspaceRoot);
		Directory.CreateDirectory(Path.Combine(repository, "watch-pr"));
		File.WriteAllText(Path.Combine(repository, "watch-pr", "SCRIPT.md"), "---\ndescription: Watch a PR.\nrun: r\ninterval: 60\ntimeLimitSeconds: 30\n---\n");
		Directory.CreateDirectory(Path.Combine(repository, "broken"));

		var library = await host.SessionRequestAsync<JsonElement>(session, "scripts", "library", new { });

		var items = library.GetProperty("items").EnumerateArray().ToList();
		Assert.Equal(["broken", "watch-pr"], items.Select(item => item.GetProperty("name").GetString()));
		Assert.Equal(("The entry has no SCRIPT.md.", JsonValueKind.Null, JsonValueKind.Null), (items[0].GetProperty("error").GetString(),
			items[0].GetProperty("description").ValueKind, items[0].GetProperty("headerPath").ValueKind));
		Assert.Equal(("repository", Path.Combine(repository, "watch-pr", "SCRIPT.md"), "Watch a PR."),
			(items[1].GetProperty("scope").GetString(), items[1].GetProperty("headerPath").GetString(), items[1].GetProperty("description").GetString()));
	}

	[Fact]
	public async Task AnAlreadyDispatchedHistoryChangeCannotRecreateADeletedSessionsScripts() {
		await using var host = await TestHost.StartAsync();
		var dispatched = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		using var resume = new ManualResetEventSlim();
		using var subscriber = host.Settings.Subscribe(ScriptSettings.KeptRuns, _ => {
			dispatched.TrySetResult();
			resume.Wait();
		});
		var session = await StartAsync(host, "late-retention");
		await ArmAsync(session, "poll", "exit 0", null);
		string saved = SavedPath(session.WorkspaceRoot);
		var setting = Task.Run(() => host.Settings.Set(ScriptSettings.KeptRuns, JsonSerializer.SerializeToElement(2)));
		try {
			await dispatched.Task.WaitAsync(TimeSpan.FromSeconds(10));
			Assert.True((await host.InvokeCommandAsync(host.WorkspaceSession.SlotId, SessionCommands.DeleteSession,
				new { id = session.SlotId, force = true, reason = "done" }, CancellationToken.None)).Ok);
			Assert.False(File.Exists(saved));
		} finally {
			resume.Set();
			await setting;
		}
		Assert.False(File.Exists(saved));
	}

	[Fact]
	public async Task ChangingTheHistoryLimitUpdatesEndedScriptsWithoutAnotherTick() {
		await using var host = await TestHost.StartAsync();
		var session = await StartAsync(host, "retention");
		var script = await ArmAsync(session, "poll", "exit 0", 60);
		await Eventually(() => Script(session, script.Id) is { State: ScriptState.Armed, Runs.Count: 1 });
		host.Time.Advance(TimeSpan.FromMinutes(1));
		await Eventually(() => Script(session, script.Id) is { State: ScriptState.Armed, Runs.Count: 2 });
		await session.Scripts.StopAsync(script.Id, CancellationToken.None);

		host.Settings.Set(ScriptSettings.KeptRuns, JsonSerializer.SerializeToElement(1));
		Assert.Single(Saved(session).Scripts.Single().Runs);
		var detail = await host.SessionRequestAsync<JsonElement>(session, "scripts", "detail", new { id = script.Id });
		Assert.Equal(1, detail.GetProperty("keptRuns").GetInt32());
		Assert.Single(detail.GetProperty("runs").EnumerateArray());
	}

	[Fact]
	public async Task AnInlineScriptHasNoLibraryOnTheWire() {
		await using var host = await TestHost.StartAsync();
		var session = await StartAsync(host, "inline");
		var script = await ArmAsync(session, "poll", "exit 0", 60);

		await Eventually(() => List(host, session) is [_]);
		var detail = await host.SessionRequestAsync<JsonElement>(session, "scripts", "detail", new { id = script.Id });

		Assert.Equal(JsonValueKind.Null, List(host, session).Single().GetProperty("library").ValueKind);
		Assert.Equal(JsonValueKind.Null, detail.GetProperty("library").ValueKind);
	}

	private static async Task<HostSession> StartAsync(TestHost host, string branch) {
		Assert.True((await host.CreateSessionAsync(new NewSessionRequest { Branch = branch, Base = "main", AgentProviderId = "structured" })).Ok);
		var session = host.Session(branch);
		await Eventually(() => session.Status.Status == SessionStatus.Idle);
		return session;
	}

	private static Task<ArmedScript> ArmAsync(HostSession session, string name, string text, long? every) =>
		session.Scripts.ArmAsync(new ScriptArming(name, $"{name} for a test", text, every, 60), CancellationToken.None);

	private static async Task TurnAsync(TestHost host, HostSession session, string prompt, string turn) {
		session.SendAgentPrompt(prompt);
		await Eventually(() => Pane(host, session).Any(message =>
			message.GetProperty("type").GetString() == "turn-completed" && message.GetProperty("turnId").GetString() == turn));
	}

	private static ArmedScript Script(HostSession session, string id) => session.Scripts.Snapshot().Single(script => script.Id == id);

	private static IReadOnlyList<JsonElement> List(TestHost host, HostSession session) =>
		host.Bridge.LastEvent(session.Address, "scripts", "list") is { } list ? [.. list.GetProperty("items").EnumerateArray()] : [];

	private static List<JsonElement> ScriptTurns(TestHost host, HostSession session) => [.. Pane(host, session)
		.Where(message => message.GetProperty("type").GetString() == "user-message"
			&& message.TryGetProperty("origin", out var origin) && origin.ValueKind == JsonValueKind.Object)];

	// Every pane row the session published, whether alone or in a batch.
	private static IEnumerable<JsonElement> Pane(TestHost host, HostSession session) =>
		host.Bridge.PostedEvents(session.Address, "agent", "pane").Concat(host.Bridge.PostedEvents(session.Address, "agent", "paneBatch")
			.SelectMany(batch => batch.GetProperty("messages").EnumerateArray()));

	private static ArmedScriptsDocument Saved(HostSession session) => SavedAt(session.WorkspaceRoot);

	private static ArmedScriptsDocument SavedAt(string worktree) => new ArmedScriptStore(new LocalFileSystem(), SavedPath(worktree)).Document;

	private static string SavedPath(string worktree) => WeaviePaths.WorkspaceArmedScriptsFile(WorkspaceId.ForPath(worktree));
}
