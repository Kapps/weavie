using System.Collections.Concurrent;
using System.Text.Json;
using Weavie.Core;
using Weavie.Core.Commands;
using Weavie.Core.Workspaces;
using Xunit;

namespace Weavie.Hosting.Tests;

/// <summary>
/// The worktree setup and teardown commands of a session: read from the repo's out-of-repo overlay, and never out of
/// the host's hands while they run.
/// </summary>
public sealed class HostCoreWorktreeCommandTests {
	// Runs until it is stopped the first time in a worktree, and ends at once the second time.
	private static readonly string HangOnce = OperatingSystem.IsWindows()
		? "if not exist started (type nul > started & ping -n 300 127.0.0.1 > nul)"
		: "[ -f started ] || { touch started; exec sleep 300; }";

	[Fact]
	public async Task SetupCommand_FromWorkspaceOverlay_RunsOnWorktreeCreate() {
		await using var host = await StartAsync("worktree.setupCommand = 'echo weavie-setup-ran'");

		await host.CreateSessionAsync("feature");

		// The "ready" toast fires only when a command actually ran; a rootless resolve would read empty and be a
		// silent Ran=false no-op. So its arrival proves the provisioner read the overlay with the workspace root.
		Assert.Equal("info", (await ToastAsync(host, "is ready")).GetProperty("level").GetString());
	}

	[Fact]
	public async Task AHungSetup_OffersStop_ThenRetry() {
		await using var host = await StartHungAsync();

		host.Time.Advance(TimeSpan.FromMinutes(5));

		await ToastAsync(host, "Setup of worktree 'feature' is still running after 5 minutes");
		Assert.True((await RunToastActionAsync(host, "Stop")).Ok);
		await ToastAsync(host, "was stopped");
		Assert.True((await RunToastActionAsync(host, "Retry")).Ok);
		await ToastAsync(host, "is ready");
		Assert.False((await host.InvokeCommandAsync(
			host.SlotId("feature"), SessionCommands.StopSetup, new { }, CancellationToken.None)).Ok);
	}

	[Fact]
	public async Task APageThatConnectsLater_HearsOfAHungSetup() {
		await using var host = await StartHungAsync();
		host.Time.Advance(TimeSpan.FromMinutes(5));
		await ToastAsync(host, "still running after 5 minutes");
		host.Time.Advance(TimeSpan.FromMinutes(3));

		await host.ConnectAsync();

		await ToastAsync(host, "still running after 8 minutes");
	}

	[Fact]
	public async Task DeletingTheSession_StopsItsSetup() {
		await using var host = await StartHungAsync();
		string worktree = host.Session("feature").WorkspaceRoot;
		host.SelectWorkspaceSession();

		var deleted = await host.DeleteSessionAsync("feature", force: true, classify: false);

		Assert.True(deleted.Ok, deleted.Error);
		Assert.False(Directory.Exists(worktree));
		Assert.Empty(await SetupHoldsAsync(host));
	}

	[Fact]
	public async Task AFailedSetup_NamesItsWorktree_AndItsNoticeGoesWithTheSession() {
		await using var host = await StartAsync("worktree.setupCommand = 'exit 3'");
		await host.CreateSessionAsync("feature");
		var failed = await ToastAsync(host, "Setup of worktree 'feature' failed (exit 3)");
		Assert.Equal("Retry", failed.GetProperty("action").GetProperty("label").GetString());
		host.SelectWorkspaceSession();

		Assert.True((await host.DeleteSessionAsync("feature", force: true, classify: false)).Ok);

		Assert.Equal(
			failed.GetProperty("key").GetString(),
			host.Bridge.LastEvent("notifications", "clear")!.Value.GetProperty("key").GetString());
	}

	[Fact]
	public async Task StoppingAHungTeardown_LetsTheDeleteFinish() {
		await using var host = await StartAsync($"worktree.teardownCommand = '''{HangOnce}'''");
		await host.CreateSessionAsync("feature");
		string worktree = host.Session("feature").WorkspaceRoot;
		string slot = host.SlotId("feature");
		host.SelectWorkspaceSession();
		var deleting = host.DeleteSessionAsync("feature", force: true, classify: false);
		await Wait.UntilAsync(() => File.Exists(Path.Combine(worktree, "started")));

		var stopped = await host.InvokeCommandAsync(host.SelectedSession.SlotId, SessionCommands.StopSetup, new { id = slot }, CancellationToken.None);

		Assert.True(stopped.Ok, stopped.Error);
		var deleted = await deleting;
		Assert.True(deleted.Ok, deleted.Error);
		Assert.False(Directory.Exists(worktree));
	}

	[Fact]
	public async Task ARunningSetup_HoldsAnUpdate_UntilItEnds() {
		await using var host = await StartHungAsync();

		Assert.Equal(["feature"], await SetupHoldsAsync(host));

		await host.InvokeCommandAsync(host.SlotId("feature"), SessionCommands.StopSetup, new { }, CancellationToken.None);
		Assert.Empty(await SetupHoldsAsync(host));
	}

	[Fact]
	public async Task ClosingTheHost_StopsARunningSetup() {
		var host = await StartHungAsync();

		await host.Core.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30));

		Assert.Empty(host.Core.RunningWorktreeCommandsForTest);
		await host.DisposeAsync();
	}

	[Fact]
	public async Task ClosingTheHost_LeavesNoNoticeForABusyUiThread() {
		var failures = new ConcurrentQueue<Exception>();
		var ui = new SerialUiDispatcher(failures.Enqueue);
		await using var host = await StartHungAsync(ui);
		using var free = new ManualResetEventSlim();
		ui.Post(free.Wait);

		await host.Core.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30));
		free.Set();

		await ui.InvokeAsync(() => Task.CompletedTask, CancellationToken.None);
		Assert.Empty(failures);
	}

	[Fact]
	public async Task TheRetryNotice_FollowsTheClearedOne_WhenTheUiThreadIsBusy() {
		var ui = new SerialUiDispatcher(static _ => { });
		await using var host = await StartHungAsync(ui);
		using var free = new ManualResetEventSlim();
		ui.Post(free.Wait);

		var stopped = await host.InvokeCommandAsync(host.SlotId("feature"), SessionCommands.StopSetup, new { }, CancellationToken.None);
		free.Set();

		Assert.True(stopped.Ok, stopped.Error);
		await ToastAsync(host, "was stopped");
		await Wait.UntilAsync(() => host.Bridge.LastEvent("notifications", "clear") is not null);
		string[] notices = [.. host.Bridge.Posted.Where(json => json.Contains("worktree-command:", StringComparison.Ordinal))];
		Assert.Contains("was stopped", notices[^1], StringComparison.Ordinal);
	}

	private static readonly string HungSetup = $"worktree.setupCommand = '''{HangOnce}'''";

	private static Task<TestHost> StartAsync(string settings) => TestHost.StartAsync(repo => Configure(repo, settings));

	private static void Configure(string repo, string settings) {
		string overlay = WeaviePaths.WorkspaceSettingsFile(WorkspaceId.ForPath(repo));
		Directory.CreateDirectory(Path.GetDirectoryName(overlay)!);
		File.WriteAllText(overlay, settings + "\n");
	}

	private static async Task<TestHost> StartHungAsync() {
		var host = await StartAsync(HungSetup);
		await HangSetupAsync(host);
		return host;
	}

	private static async Task<TestHost> StartHungAsync(IUiDispatcher ui) {
		var host = TestHost.CreateUnstarted(ui);
		Configure(host.RepoRoot, HungSetup);
		await host.Core.StartAsync();
		await host.ConnectAsync();
		await HangSetupAsync(host);
		return host;
	}

	private static async Task HangSetupAsync(TestHost host) {
		await host.CreateSessionAsync("feature");
		string started = Path.Combine(host.Session("feature").WorkspaceRoot, "started");
		await Wait.UntilAsync(() => File.Exists(started));
	}

	private static async Task<IReadOnlyList<string>> SetupHoldsAsync(TestHost host) {
		host.Core.BeginDrain(() => { }, manual: true);
		host.Core.EvaluateDrainForTest();
		var pending = await Wait.ForAsync(() => host.Bridge.LastEvent("updates", "pending"));
		return [.. pending.GetProperty("holds").EnumerateArray()
			.Where(hold => hold.GetProperty("reason").GetString() == "worktree-setup")
			.Select(hold => hold.GetProperty("session").GetString()!)];
	}

	private static Task<JsonElement> ToastAsync(TestHost host, string text) => Wait.ForAsync(() =>
		host.Bridge.LastEvent("notifications", "show") is { } toast
			&& toast.GetProperty("message").GetString()!.Contains(text, StringComparison.Ordinal)
				? toast
				: (JsonElement?)null);

	private static Task<CommandResult> RunToastActionAsync(TestHost host, string label) {
		var action = host.Bridge.LastEvent("notifications", "show")!.Value.GetProperty("action");
		Assert.Equal(label, action.GetProperty("label").GetString());
		return host.InvokeCommandAsync(
			host.WorkspaceSession.SlotId,
			action.GetProperty("commandId").GetString()!,
			JsonDocument.Parse(action.GetProperty("argsJson").GetString()!).RootElement,
			CancellationToken.None);
	}
}
