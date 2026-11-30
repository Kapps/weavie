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
		Assert.Equal(wake, Assert.Single(_fixture.Scripts.TakeWakes()));
		Assert.StartsWith("Script 'build' failed: exit 2 after 3 s; it is stopped.\n\nLast 64 KB of 68.4 KB:\n", wake.Text, StringComparison.Ordinal);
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
		store.Save(new ArmedScriptsDocument([script], [new ScriptWake("n", "look")]));

		var loaded = new ArmedScriptStore(new LocalFileSystem(), _fixture.StorePath).Document;

		var back = Assert.Single(loaded.Scripts);
		Assert.Equal(script with { Runs = back.Runs }, back);
		Assert.Equal(run with { Calls = back.Runs[0].Calls, Wakes = back.Runs[0].Wakes }, back.Runs[0]);
		Assert.Equal(run.Calls, back.Runs[0].Calls);
		Assert.Equal(run.Wakes, back.Runs[0].Wakes);
		Assert.Equal(new ScriptWake("n", "look"), Assert.Single(loaded.PendingWakes));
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

		await _fixture.Scripts.EndArmedFromAsync(2);

		Assert.Equal(ScriptState.Running, _fixture.Script("early").State);
		Assert.Equal((ScriptState.Stopped, ScriptRunOutcome.Stopped), (_fixture.Script("late").State, _fixture.Script("late").Runs[^1].Outcome));
		Assert.Single(runs, run => run.Exit.Task.IsCanceled);
	}

	[Fact]
	public async Task ArmingALiveNameAgain_ReplacesIt() {
		var first = await _fixture.ArmAsync("chart", 60, 30);
		var running = await _fixture.Process.NextAsync();

		var second = await _fixture.ArmAsync("chart", 30, 30);

		Assert.True(running.Exit.Task.IsCanceled);
		Assert.Equal(second.Id, _fixture.Script("chart").Id);
		Assert.NotEqual(first.Id, second.Id);
		Assert.Equal(second.Id, (await _fixture.Process.NextAsync()).Launch.ScriptId);
	}

	[Fact]
	public async Task AScriptOver64KiB_IsRefused() {
		var arming = new ScriptArming("big", "too big", new string('x', ArmedScripts.MaxScriptBytes + 1), null, 10);

		var refused = await Assert.ThrowsAsync<ScriptException>(() => _fixture.Scripts.ArmAsync(arming));

		Assert.Contains("the limit is 65,536", refused.Message, StringComparison.Ordinal);
		Assert.Empty(_fixture.Scripts.Snapshot());
	}

	[Fact]
	public async Task EndingAll_DropsEveryRow_AndTellsTheUserWhichWereLive() {
		await _fixture.ArmAsync("a", 60, 30);
		await _fixture.Process.NextAsync();

		await _fixture.Scripts.EndAllAsync("the conversation was cleared");

		Assert.Empty(_fixture.Scripts.Snapshot());
		Assert.Equal("Ended scripts 'a': the conversation was cleared.", Assert.Single(_fixture.Host.Notices));
	}
}
