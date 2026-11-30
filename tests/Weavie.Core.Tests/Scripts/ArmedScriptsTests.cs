using System.Text.Json;
using Weavie.Core.Configuration;
using Weavie.Core.FileSystem;
using Weavie.Core.Scripts;
using Xunit;

namespace Weavie.Core.Tests.Scripts;

[Collection("Settings")]
public sealed class ArmedScriptsTests : IAsyncLifetime {
	private readonly ScriptFixture _fixture = new();

	public Task InitializeAsync() => _fixture.OpenAsync();

	public Task DisposeAsync() => _fixture.DisposeAsync().AsTask();

	private ManualTimeProvider Time => _fixture.Time;

	private static DateTimeOffset At(int seconds) => ManualTimeProvider.Epoch.AddSeconds(seconds);

	[Fact]
	public async Task TicksAreMeasuredFromEachRunsStart_AndALiveRunSkipsTicksWithOneWakePerRun() {
		await _fixture.ArmAsync("poll", 10, 100);
		var first = await _fixture.Process.NextAsync();
		Time.Advance(TimeSpan.FromSeconds(4));
		first.End(0);
		await Wait.UntilAsync(() => _fixture.Script("poll").State == ScriptState.Armed);
		Assert.Equal(At(10), _fixture.Script("poll").NextRun);

		Time.Advance(TimeSpan.FromSeconds(6));
		var second = await _fixture.Process.NextAsync();
		Assert.Equal(At(10), _fixture.Script("poll").Runs[^1].Started);
		Time.Advance(TimeSpan.FromSeconds(20));
		await Wait.UntilAsync(() => _fixture.Host.Wakes.Count == 1);
		second.End(0);
		await Wait.UntilAsync(() => _fixture.Script("poll").State == ScriptState.Armed);
		Assert.Equal(At(40), _fixture.Script("poll").NextRun);
		Assert.Contains("still running at its next tick", Assert.Single(_fixture.Script("poll").Runs[^1].Wakes), StringComparison.Ordinal);

		Time.Advance(TimeSpan.FromSeconds(10));
		var third = await _fixture.Process.NextAsync();
		Time.Advance(TimeSpan.FromSeconds(10));
		await Wait.UntilAsync(() => _fixture.Host.Wakes.Count == 2);
		Assert.All(_fixture.Host.Wakes, wake => Assert.Equal("poll", wake.ScriptName));
		third.End(0);
	}

	[Fact]
	public async Task ARunPassingItsLimit_IsKilled_AndTheScriptFails() {
		await _fixture.ArmAsync("slow", null, 5);
		var run = await _fixture.Process.NextAsync();
		run.Print("partial");
		Time.Advance(TimeSpan.FromSeconds(5));

		await Wait.UntilAsync(() => _fixture.Script("slow").State == ScriptState.Failed);
		var script = _fixture.Script("slow");
		Assert.True(run.Exit.Task.IsCanceled);
		Assert.Equal("passed its 5 s limit", script.Failure);
		Assert.Equal((ScriptRunOutcome.TimedOut, "partial"), (script.Runs[^1].Outcome, script.Runs[^1].Output));
		var wake = Assert.Single(_fixture.Host.Wakes);
		Assert.StartsWith("Script 'slow' failed: passed its 5 s limit; it is stopped.", wake.Text, StringComparison.Ordinal);
	}

	[Fact]
	public async Task ANonZeroExit_FailsAndStopsTheScript_AndWakesWithTheOutputTailAndWhatWasDropped() {
		await _fixture.ArmAsync("build", 60, 30);
		var run = await _fixture.Process.NextAsync();
		run.Print(new string('x', 70_000));
		run.Print("tail-end");
		Time.Advance(TimeSpan.FromSeconds(3));
		run.End(2);

		await Wait.UntilAsync(() => _fixture.Script("build").State == ScriptState.Failed);
		var script = _fixture.Script("build");
		var last = script.Runs[^1];
		Assert.Equal(("exit 2 after 3 s", 2, ScriptRunOutcome.Failed), (script.Failure, last.ExitCode, last.Outcome));
		Assert.Equal(70_008 - ScriptOutputTail.Capacity, last.DroppedBytes);
		Assert.Equal(ScriptOutputTail.Capacity, last.Output.Length);
		Assert.EndsWith("tail-end", last.Output, StringComparison.Ordinal);
		Assert.Null(script.NextRun);
		var wake = Assert.Single(_fixture.Host.Wakes);
		Assert.Equal((wake, script.Id), (Assert.Single(_fixture.Scripts.PendingWakes()), wake.ScriptId));
		Assert.StartsWith("Script 'build' failed: exit 2 after 3 s; it is stopped.\n\nLast 64 KB of 68.4 KB:\n", wake.Text, StringComparison.Ordinal);
		_fixture.Scripts.Deliver(sent => Assert.Equal([wake], sent));
		Assert.Empty(new ArmedScriptStore(new LocalFileSystem(), _fixture.StorePath).Document.PendingWakes);
	}

	[Fact]
	public async Task OnlyTheConfiguredNumberOfRunsIsKept() {
		using (var two = JsonDocument.Parse("2")) _fixture.Settings.Set(ScriptSettings.KeptRuns, two.RootElement);
		await _fixture.ArmAsync("count", 1, 30);
		for (int index = 0; index < 3; index++) {
			var run = await _fixture.Process.NextAsync();
			run.Print($"run {index}");
			run.End(0);
			await Wait.UntilAsync(() => _fixture.Script("count").State == ScriptState.Armed);
			Time.Advance(TimeSpan.FromSeconds(1));
		}

		await _fixture.Process.NextAsync();
		Assert.Equal(["run 2", ""], _fixture.Script("count").Runs.Select(run => run.Output));
	}

	[Fact]
	public void TheStore_RoundTripsScriptsRunsAndWakes() {
		var store = new ArmedScriptStore(new LocalFileSystem(), _fixture.StorePath);
		var run = new ScriptRun {
			Started = At(1),
			Ended = At(2),
			ExitCode = 0,
			Outcome = ScriptRunOutcome.Succeeded,
			Output = "ok",
			DroppedBytes = 7,
			Calls = [new ScriptCall("runCommand", "weavie.tab.close", true, 12, null)],
			Wakes = ["look"],
		};
		var script = new ArmedScript {
			Id = "id1",
			Name = "n",
			Description = "d",
			Script = "s",
			IntervalSeconds = null,
			TimeLimitSeconds = 9,
			ArmedTurn = 3,
			State = ScriptState.Done,
			Failure = null,
			NextRun = null,
			Runs = [run],
		};
		store.Save(new ArmedScriptsDocument([script], [new ScriptWake("w1", "id1", "n", 4, "look")]));

		var loaded = new ArmedScriptStore(new LocalFileSystem(), _fixture.StorePath).Document;

		var back = Assert.Single(loaded.Scripts);
		Assert.Equal(script with { Runs = back.Runs }, back);
		Assert.Equal(run with { Calls = back.Runs[0].Calls, Wakes = back.Runs[0].Wakes }, back.Runs[0]);
		Assert.Equal(run.Calls, back.Runs[0].Calls);
		Assert.Equal(run.Wakes, back.Runs[0].Wakes);
		Assert.Equal(new ScriptWake("w1", "id1", "n", 4, "look"), Assert.Single(loaded.PendingWakes));
	}

	[Fact]
	public async Task AfterARestart_ARunThatWasGoingIsInterrupted_NotFailed_AndOneCatchUpRunStartsAtOnce() {
		await _fixture.ArmAsync("watch", 60, 30);
		await _fixture.Process.NextAsync();
		await _fixture.Scripts.DisposeAsync();
		Time.Advance(TimeSpan.FromSeconds(300));

		await _fixture.OpenAsync();

		var caughtUp = await _fixture.Process.NextAsync();
		var script = _fixture.Script("watch");
		Assert.Equal((ScriptState.Running, null), (script.State, script.Failure));
		Assert.Equal(ScriptRunOutcome.Interrupted, script.Runs[0].Outcome);
		Assert.Equal(At(300), script.Runs[1].Started);
		caughtUp.End(0);
		await Wait.UntilAsync(() => _fixture.Script("watch").State == ScriptState.Armed);
		Assert.Equal(At(360), _fixture.Script("watch").NextRun);
		Assert.True(_fixture.Process.Idle);
		Assert.Empty(_fixture.Host.Wakes);
	}

	[Fact]
	public async Task ARewindEndsOnlyTheScriptsArmedInOrAfterItsTurn() {
		await _fixture.ArmAsync("early", 60, 30);
		_fixture.Host.Turn = 3;
		await _fixture.ArmAsync("late", 60, 30);
		var runs = new[] { await _fixture.Process.NextAsync(), await _fixture.Process.NextAsync() };

		await _fixture.Scripts.EndArmedFromAsync(2, CancellationToken.None);

		Assert.Equal(ScriptState.Running, _fixture.Script("early").State);
		Assert.Equal((ScriptState.Stopped, ScriptRunOutcome.Stopped), (_fixture.Script("late").State, _fixture.Script("late").Runs[^1].Outcome));
		Assert.Single(runs, run => run.Exit.Task.IsCanceled);
	}

	[Fact]
	public async Task ArmingALiveNameAgain_ReplacesIt() {
		var first = await _fixture.ArmAsync("chart", 60, 30);
		var running = await _fixture.Process.NextAsync();

		var second = await _fixture.ArmAsync("chart", 30, 30);

		await Wait.UntilAsync(() => running.Exit.Task.IsCanceled);
		Assert.Equal(second.Id, _fixture.Script("chart").Id);
		Assert.NotEqual(first.Id, second.Id);
		Assert.Equal(second.Id, (await _fixture.Process.NextAsync()).Launch.ScriptId);
	}

	[Fact]
	public async Task AScriptOver64KiB_IsRefused() {
		var arming = new ScriptArming("big", "too big", new string('x', ArmedScripts.MaxScriptBytes + 1), null, 10);

		var refused = await Assert.ThrowsAsync<ScriptException>(() => _fixture.Scripts.ArmAsync(arming, CancellationToken.None));

		Assert.Contains("the limit is 65,536", refused.Message, StringComparison.Ordinal);
		Assert.Empty(_fixture.Scripts.Snapshot());
	}

	[Fact]
	public async Task EndingAll_DropsEveryRow_AndTellsTheUserWhichWereLive() {
		await _fixture.ArmAsync("a", 60, 30);
		await _fixture.Process.NextAsync();

		await _fixture.Scripts.EndAllAsync("the conversation was cleared", CancellationToken.None);

		Assert.Empty(_fixture.Scripts.Snapshot());
		Assert.Equal("Ended scripts 'a': the conversation was cleared.", Assert.Single(_fixture.Host.Notices));
	}

	[Fact]
	public async Task ArmingALiveNameAgain_StartsTheNewScriptOnlyOnceTheOldRunHasEnded() {
		await _fixture.ArmAsync("chart", 60, 30);
		var running = await _fixture.Process.NextAsync();
		_fixture.Process.HoldKills = true;

		var second = await _fixture.ArmAsync("chart", 30, 30);
		await running.Killed.Task.WaitAsync(TimeSpan.FromSeconds(5));
		await Task.Delay(100);

		Assert.True(_fixture.Process.Idle);
		_fixture.Process.HoldKills = false;
		running.Exit.SetCanceled();
		Assert.Equal(second.Id, (await _fixture.Process.NextAsync()).Launch.ScriptId);
	}

	[Fact]
	public async Task AnArmingCallerThatStopsWaiting_StillLeavesNoTwoRunsOfOneName() {
		await _fixture.ArmAsync("chart", 60, 30);
		var running = await _fixture.Process.NextAsync();
		_fixture.Process.HoldKills = true;
		using var gaveUp = new CancellationTokenSource();
		var stopping = _fixture.Scripts.StopAsync(_fixture.Script("chart").Id, gaveUp.Token);
		await running.Killed.Task.WaitAsync(TimeSpan.FromSeconds(5));
		await gaveUp.CancelAsync();
		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => stopping);

		var second = await _fixture.ArmAsync("chart", 30, 30);
		await Task.Delay(100);

		Assert.True(_fixture.Process.Idle);
		_fixture.Process.HoldKills = false;
		running.Exit.SetCanceled();
		Assert.Equal(second.Id, (await _fixture.Process.NextAsync()).Launch.ScriptId);
	}

	[Fact]
	public async Task AScriptReArmingItsOwnName_InstallsItsSuccessor() {
		var first = await _fixture.ArmAsync("self", 60, 30);
		var running = await _fixture.Process.NextAsync();

		using var armed = await _fixture.CallAsync(running.Launch.Token, "armScript",
			"""{"name":"self","description":"re-armed","script":"echo again","interval":30,"timeLimitSeconds":30}""");

		Assert.False(ScriptFixture.IsError(armed));
		var next = await _fixture.Process.NextAsync();
		Assert.NotEqual(first.Id, next.Launch.ScriptId);
		Assert.Equal(("re-armed", ScriptState.Running), (_fixture.Script("self").Description, _fixture.Script("self").State));
	}

	[Fact]
	public async Task ReArmingAFailedScript_DropsTheWakeItsFailureLeft() {
		await _fixture.ArmAsync("build", null, 30);
		(await _fixture.Process.NextAsync()).End(2);
		await Wait.UntilAsync(() => _fixture.Scripts.PendingWakes().Count == 1);

		await _fixture.ArmAsync("build", null, 30);

		Assert.Empty(_fixture.Scripts.PendingWakes());
	}

	[Fact]
	public async Task ARewind_DropsTheWakesOfScriptsItCuts_EvenOnceTheirRowsArePruned() {
		using (var one = JsonDocument.Parse("1")) _fixture.Settings.Set(ScriptSettings.KeptRuns, one.RootElement);
		_fixture.Host.Turn = 3;
		await _fixture.ArmAsync("late", null, 30);
		(await _fixture.Process.NextAsync()).End(2);
		await Wait.UntilAsync(() => _fixture.Scripts.PendingWakes().Count == 1);
		await _fixture.ArmAsync("other", null, 30);
		(await _fixture.Process.NextAsync()).End(0);
		await Wait.UntilAsync(() => _fixture.Scripts.Snapshot() is [{ Name: "other", State: ScriptState.Done }]);

		await _fixture.Scripts.EndArmedFromAsync(2, CancellationToken.None);

		Assert.Empty(_fixture.Scripts.PendingWakes());
	}

	[Fact]
	public async Task AnArmThatReadItsTurnBeforeARewindCutIt_IsRefused_ButALaterArmInThatTurnIsNot() {
		_fixture.Host.Turn = 3;
		using var held = new SemaphoreSlim(0);
		_fixture.Host.HeldTurnRead = held;
		var arming = Task.Run(() => _fixture.ArmAsync("late", 60, 30));
		Assert.True(await _fixture.Host.TurnRead.WaitAsync(TimeSpan.FromSeconds(5)));

		await _fixture.Scripts.EndArmedFromAsync(2, CancellationToken.None);
		held.Release();

		var refused = await Assert.ThrowsAsync<ScriptException>(() => arming);
		Assert.Equal("The conversation was rewound; nothing was armed.", refused.Message);
		Assert.Empty(_fixture.Scripts.Snapshot());
		_fixture.Host.HeldTurnRead = null;
		await _fixture.ArmAsync("late", 60, 30);
		await Wait.UntilAsync(() => _fixture.Scripts.Snapshot() is [{ Name: "late", State: ScriptState.Running }]);
	}

	[Fact]
	public async Task ReArmingAName_DropsTheWakesOfItsPrunedEarlierRows() {
		using (var one = JsonDocument.Parse("1")) _fixture.Settings.Set(ScriptSettings.KeptRuns, one.RootElement);
		await _fixture.ArmAsync("build", null, 30);
		(await _fixture.Process.NextAsync()).End(2);
		await Wait.UntilAsync(() => _fixture.Scripts.PendingWakes().Count == 1);
		await _fixture.ArmAsync("other", null, 30);
		(await _fixture.Process.NextAsync()).End(0);
		await Wait.UntilAsync(() => _fixture.Scripts.Snapshot() is [{ Name: "other", State: ScriptState.Done }]);

		await _fixture.ArmAsync("build", null, 30);

		Assert.Empty(_fixture.Scripts.PendingWakes());
	}

	[Fact]
	public async Task AStopDuringADelivery_WaitsForItsSend_SoNoWakeIsSentAfterTheStopReturns() {
		var script = await _fixture.ArmAsync("poll", 60, 30);
		await _fixture.Process.NextAsync();
		Assert.True(_fixture.Scripts.Wake(script, "one"));
		var sending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		using var release = new ManualResetEventSlim();
		List<string> sent = [];
		var delivery = Task.Run(() => _fixture.Scripts.Deliver(wakes => {
			sending.SetResult();
			release.Wait();
			sent.AddRange(wakes.Select(wake => wake.Text));
		}));
		await sending.Task;

		var stop = _fixture.Scripts.StopAsync(script.Id, CancellationToken.None);

		Assert.False(stop.IsCompleted);
		Assert.True(_fixture.Script("poll").Live);
		release.Set();
		Assert.True(await stop);
		await delivery;
		Assert.Equal(["one"], sent);
		Assert.Empty(_fixture.Scripts.PendingWakes());
		_fixture.Scripts.Deliver(_ => Assert.Fail("A stopped script's wake was sent."));
	}

	[Fact]
	public async Task AWakeStoppedBeforeItsDelivery_IsNeverSent() {
		var script = await _fixture.ArmAsync("poll", 60, 30);
		await _fixture.Process.NextAsync();
		Assert.True(_fixture.Scripts.Wake(script, "one"));

		Assert.True(await _fixture.Scripts.StopAsync(script.Id, CancellationToken.None));

		_fixture.Scripts.Deliver(_ => Assert.Fail("A stopped script's wake was sent."));
	}

	[Fact]
	public async Task ADeliveryWhoseSendFails_LeavesItsWakesSavedForTheNext() {
		var script = await _fixture.ArmAsync("poll", 60, 30);
		await _fixture.Process.NextAsync();
		Assert.True(_fixture.Scripts.Wake(script, "one"));

		Assert.Throws<InvalidOperationException>(() => _fixture.Scripts.Deliver(_ => throw new InvalidOperationException("no agent")));

		List<string> sent = [];
		_fixture.Scripts.Deliver(wakes => sent.AddRange(wakes.Select(wake => wake.Text)));
		Assert.Equal(["one"], sent);
	}

	[Theory]
	[InlineData(ArmedScripts.MaxSeconds + 1, 30)]
	[InlineData(60, ArmedScripts.MaxSeconds + 1)]
	public async Task ATimeWeavieCannotTime_IsRefusedWithTheLimit(long interval, long limit) {
		var arming = new ScriptArming("far", "too far", "echo hi", interval, limit);

		var refused = await Assert.ThrowsAsync<ScriptException>(() => _fixture.Scripts.ArmAsync(arming, CancellationToken.None));

		Assert.Contains("from 1 to 4294967 (about 49 days)", refused.Message, StringComparison.Ordinal);
		Assert.Empty(_fixture.Scripts.Snapshot());
	}

	[Fact]
	public async Task AFailureAndItsWake_AreSavedInOneChange() {
		List<(ScriptState State, int Wakes)> saved = [];
		_fixture.Scripts.Changed += () => {
			var document = new ArmedScriptStore(new LocalFileSystem(), _fixture.StorePath).Document;
			if (document.Scripts.Count > 0) lock (saved) saved.Add((document.Scripts[^1].State, document.PendingWakes.Count));
		};
		await _fixture.ArmAsync("build", null, 30);
		(await _fixture.Process.NextAsync()).End(2);

		await Wait.UntilAsync(() => {
			lock (saved) return saved.Contains((ScriptState.Failed, 1));
		});

		lock (saved) Assert.DoesNotContain((ScriptState.Failed, 0), saved);
	}

	[Fact]
	public async Task AnErrorOfWeaviesOwnInARun_FailsTheScriptWithAWake_AndTheOthersStillEnd() {
		await _fixture.ArmAsync("other", 60, 30);
		await _fixture.Process.NextAsync();
		_fixture.Process.Fault = new InvalidOperationException("boom");

		await _fixture.ArmAsync("broken", 60, 30);

		await Wait.UntilAsync(() => _fixture.Script("broken").State == ScriptState.Failed);
		Assert.Equal("Weavie could not run it: boom", _fixture.Script("broken").Failure);
		Assert.Equal("broken", Assert.Single(_fixture.Host.Wakes).ScriptName);
		await _fixture.Scripts.EndAllAsync("the conversation was cleared", CancellationToken.None);
		Assert.Empty(_fixture.Scripts.Snapshot());
	}

	[Fact]
	public async Task AStopThatCannotBeSaved_SaysSo() {
		if (OperatingSystem.IsWindows()) return;
		var script = await _fixture.ArmAsync("poll", 60, 30);
		await _fixture.Process.NextAsync();
		string folder = Path.GetDirectoryName(_fixture.StorePath)!;
		var mode = File.GetUnixFileMode(folder);
		File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserExecute);
		try {
			var refused = await Assert.ThrowsAsync<ScriptException>(() => _fixture.Scripts.StopAsync(script.Id, CancellationToken.None));

			Assert.StartsWith("The script is stopped until Weavie restarts, but stopping it could not be saved: ", refused.Message, StringComparison.Ordinal);
		} finally {
			File.SetUnixFileMode(folder, mode);
		}
	}

	[Fact]
	public async Task ClosingForAnUnload_RefusesLaterArms_UnlessScriptsAreLiveAndPausingIsNotAgreed() {
		Assert.True(_fixture.Scripts.TryCloseForUnload(pause: false, out var none));
		Assert.Empty(none);
		var refused = await Assert.ThrowsAsync<ScriptException>(() => _fixture.ArmAsync("late", 60, 30));
		Assert.Equal("The session is unloading; nothing was armed.", refused.Message);

		_fixture.Scripts.Reopen();
		await _fixture.ArmAsync("poll", 60, 30);

		Assert.False(_fixture.Scripts.TryCloseForUnload(pause: false, out var live));
		Assert.Equal("poll", Assert.Single(live).Name);
		await _fixture.ArmAsync("still", 60, 30);
		Assert.True(_fixture.Scripts.TryCloseForUnload(pause: true, out _));
	}

	[Fact]
	public async Task AWake_IsKeptOnlyWhileItsScriptIsLive_AndEndingAScriptDropsItsWakes() {
		var early = await _fixture.ArmAsync("early", 60, 30);
		_fixture.Host.Turn = 3;
		var late = await _fixture.ArmAsync("late", 60, 30);
		await _fixture.Process.NextAsync();
		await _fixture.Process.NextAsync();
		Assert.True(_fixture.Scripts.Wake(early, "early news"));
		Assert.True(_fixture.Scripts.Wake(late, "late news"));

		await _fixture.Scripts.EndArmedFromAsync(2, CancellationToken.None);

		Assert.Equal([early.Id], _fixture.Scripts.PendingWakes().Select(wake => wake.ScriptId));
		Assert.False(_fixture.Scripts.Wake(late, "after the rewind"));
		await _fixture.Scripts.EndAllAsync("the conversation was cleared", CancellationToken.None);
		Assert.False(_fixture.Scripts.Wake(early, "after the clear"));
		Assert.Empty(_fixture.Scripts.PendingWakes());
	}

	[Fact]
	public async Task DeliveringWakes_DropsOnlyThoseDelivered() {
		var script = await _fixture.ArmAsync("poll", 60, 30);
		await _fixture.Process.NextAsync();
		Assert.True(_fixture.Scripts.Wake(script, "one"));

		_fixture.Scripts.Deliver(_ => Assert.True(_fixture.Scripts.Wake(script, "two")));

		Assert.Equal(["two"], new ArmedScriptStore(new LocalFileSystem(), _fixture.StorePath).Document.PendingWakes.Select(wake => wake.Text));
	}

	[Fact]
	public async Task OnlyTheConfiguredNumberOfEndedScriptsIsKept() {
		using (var two = JsonDocument.Parse("2")) _fixture.Settings.Set(ScriptSettings.KeptRuns, two.RootElement);
		foreach (string name in new[] { "a", "b", "c" }) {
			await _fixture.ArmAsync(name, null, 30);
			(await _fixture.Process.NextAsync()).End(0);
			await Wait.UntilAsync(() => _fixture.Script(name).State == ScriptState.Done);
		}
		await _fixture.ArmAsync("live", 60, 30);

		Assert.Equal(["b", "c", "live"], _fixture.Scripts.Snapshot().Select(script => script.Name));
	}
}
