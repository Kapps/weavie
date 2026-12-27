using Weavie.Core.Worktrees;
using Xunit;

namespace Weavie.Core.Tests;

/// <summary><see cref="ShellWorktreeProvisioner"/> and its <see cref="WorktreeCommandRunner"/> against the real shell.</summary>
public sealed class ShellWorktreeProvisionerTests : IAsyncLifetime {
	private static readonly string Hang = OperatingSystem.IsWindows() ? "ping -n 300 127.0.0.1 > nul" : "sleep 300";

	private readonly TempDirectory _dir = new("weavie-prov");
	private readonly ManualTimeProvider _time = new();
	private readonly WorktreeCommandRunner _runner;

	public ShellWorktreeProvisionerTests() {
		_runner = new WorktreeCommandRunner(_time);
	}

	public Task InitializeAsync() => Task.CompletedTask;

	public async Task DisposeAsync() {
		await _runner.DisposeAsync();
		_dir.Dispose();
	}

	[Fact]
	public async Task EmptyCommand_IsNoOp() {
		var provisioner = Provisioner("", "   ");

		var setup = await provisioner.RunSetupAsync(_dir.Path);
		var teardown = await provisioner.RunTeardownAsync(_dir.Path);

		Assert.False(setup.Ran);
		Assert.True(setup.Succeeded);
		Assert.False(teardown.Ran);
	}

	[Fact]
	public async Task RunSetup_RunsCommand_CapturesOutput_AndRaisesEvents() {
		WorktreeCommandPhase? started = null;
		WorktreeCommandResult? finished = null;
		_runner.Starting += run => started = run.Phase;
		_runner.Finished += (_, result) => finished = result;

		var result = await Provisioner("echo weavie-ok", "").RunSetupAsync(_dir.Path);

		Assert.True(result.Ran);
		Assert.Equal(0, result.ExitCode);
		Assert.True(result.Succeeded);
		Assert.Contains("weavie-ok", result.Output);
		Assert.Equal(WorktreeCommandPhase.Setup, started);
		Assert.Same(result, finished);
		Assert.Empty(_runner.Running);
	}

	[Fact]
	public async Task NonZeroExit_IsSurfacedAsFailure() {
		var result = await Provisioner("exit 3", "").RunSetupAsync(_dir.Path);

		Assert.True(result.Ran);
		Assert.Equal(3, result.ExitCode);
		Assert.False(result.Succeeded);
	}

	[Fact]
	public async Task Stop_EndsAHungCommand_AndKeepsWhatItPrinted() {
		var setup = Provisioner($"echo restoring&& {Hang}", "").RunSetupAsync(_dir.Path);
		var run = _runner.Find(_dir.Path)!;
		await Wait.UntilAsync(() => run.LastLine == "restoring");

		Assert.True(await run.StopAsync());

		var result = await setup;
		Assert.True(result.Stopped);
		Assert.False(result.Succeeded);
		Assert.Contains("restoring", result.Output);
		Assert.Empty(_runner.Running);
		Assert.True((await Provisioner("exit 0", "").RunSetupAsync(_dir.Path)).Succeeded);
	}

	[Fact]
	public async Task LastLine_IsTheLastReadableText() {
		if (OperatingSystem.IsWindows()) return;
		WorktreeCommandRun? run = null;
		_runner.Finished += (finished, _) => run = finished;

		await Provisioner(@"printf 'first\n\033[32mResolving\033[0m packages\r\n\033[2K\033[1G\n\033]0;title\007'", "").RunSetupAsync(_dir.Path);

		Assert.Equal("Resolving packages", run!.LastLine);
	}

	[Fact]
	public async Task Stop_BeforeTheCommandIsKnown_NeverStartsIt() {
		bool started = false;
		_runner.Starting += _ => started = true;
		var unknown = new TaskCompletionSource<string>();
		var setup = _runner.RunAsync(WorktreeCommandPhase.Setup, _dir.Path, () => unknown.Task, TimeSpan.FromMinutes(5));

		Assert.True(await _runner.Find(_dir.Path)!.StopAsync());

		Assert.False((await setup).Ran);
		Assert.False(started);
	}

	[Fact]
	public async Task AWorktreeRunsOneCommandAtATime() {
		_ = Provisioner(Hang, "").RunSetupAsync(_dir.Path);

		await Assert.ThrowsAsync<InvalidOperationException>(() => Provisioner("", "exit 0").RunTeardownAsync(_dir.Path));
	}

	[Fact]
	public async Task Dispose_StopsWhatRuns_AndRefusesNewRuns() {
		var setup = Provisioner(Hang, "").RunSetupAsync(_dir.Path);

		await _runner.DisposeAsync();

		Assert.True((await setup).Stopped);
		Assert.True((await Provisioner("echo late", "").RunSetupAsync(_dir.Path)).Stopped);
	}

	[Fact]
	public async Task ACommandThatOutlastsItsNoticeTime_IsReportedOnce() {
		var reported = new List<WorktreeCommandRun>();
		_runner.RunningLong += reported.Add;
		_ = Provisioner(Hang, "").RunSetupAsync(_dir.Path);
		var run = _runner.Find(_dir.Path)!;
		await Wait.UntilAsync(() => _time.Scheduled == 1);

		_time.Advance(TimeSpan.FromMinutes(4));
		Assert.False(run.IsLong);
		_time.Advance(TimeSpan.FromMinutes(1));
		await Wait.UntilAsync(() => reported.Count == 1);
		_time.Advance(TimeSpan.FromMinutes(30));

		Assert.True(run.IsLong);
		Assert.Same(run, Assert.Single(reported));
		Assert.Equal(TimeSpan.FromMinutes(35), run.Elapsed);
	}

	private ShellWorktreeProvisioner Provisioner(string setup, string teardown) =>
		new(_runner, () => Task.FromResult(setup), () => teardown, () => TimeSpan.FromMinutes(5));
}
