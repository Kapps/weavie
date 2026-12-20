using Weavie.Hosting.Desktop;
using Weavie.Hosting.Messaging;
using Xunit;

namespace Weavie.Hosting.Tests;

public sealed partial class DesktopUpdateDownloadTests {
	[Fact]
	public async Task VetoDiscardsAnAttemptWithoutConsumingNextQuitConsent() {
		using var app = new Fixture("Ask");
		var offer = await StartAndMakeReadyAsync(app);
		app.Updater.InstallOnNextQuit(offer.Channel);
		var quit = app.Updater.ApplicationQuit;
		Assert.True(quit.Begin());
		var disposing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var completion = quit.CompleteAfterAsync(disposing.Task);
		Assert.False(completion.IsCompleted);

		quit.Cancel();
		disposing.SetResult();
		Assert.Null(await completion);
		Assert.Equal(DesktopInstallOnQuit.Once, app.Updater.Status.InstallOnQuit);

		var clean = Assert.IsType<DesktopInstallDecision>(await FinishQuitAsync(app.Updater));
		Assert.False(clean.Relaunch);
		Assert.Equal(DesktopInstallOnQuit.None, app.Updater.Status.InstallOnQuit);
	}

	[Fact]
	public async Task ClosingAWorkspaceToWelcomeLeavesAReadyUpdateArmedForAppQuit() {
		LoginShellEnvironment.MarkImported();
		using var temp = new TempDirectory("desktop-close-to-welcome");
		using var app = new Fixture("Ask");
		using var services = app.CreateHostServices();
		await using var workspace = new RestartWindow(services, temp.CreateDirectory("workspace"));
		await workspace.StartAsync();
		var offer = await StartAndMakeReadyAsync(app);
		app.Updater.InstallOnNextQuit(offer.Channel);

		await workspace.DisposeAsync();
		Assert.Null(await app.Updater.ApplicationQuit.CompleteAfterAsync(Task.CompletedTask));
		Assert.Equal(DesktopInstallOnQuit.Once, app.Updater.Status.InstallOnQuit);

		var decision = Assert.IsType<DesktopInstallDecision>(await FinishQuitAsync(app.Updater));
		Assert.Equal(offer.Build, decision.Archive.Release.Identity.Build);
		Assert.False(decision.Relaunch);
	}

	[Fact]
	public async Task FailedShutdownCannotProduceAnInstallDecision() {
		using var app = new Fixture("Always");
		await StartAndMakeReadyAsync(app);
		var quit = app.Updater.ApplicationQuit;
		Assert.True(quit.Begin());
		await Assert.ThrowsAsync<IOException>(() => quit.CompleteAfterAsync(Task.FromException(new IOException("Shutdown interrupted"))));
		Assert.Null(await quit.CompleteAfterAsync(Task.CompletedTask));
	}

	[Fact]
	public async Task AWindowDisposalFailureReportedBeforeTheLoopEndsPreventsInstallation() {
		using var app = new Fixture("Always");
		await StartAndMakeReadyAsync(app);
		var quit = app.Updater.ApplicationQuit;
		Assert.True(quit.Begin());
		quit.RecordFailure();
		Assert.Null(await quit.CompleteAfterAsync(Task.CompletedTask));
	}

	[Fact]
	public async Task RemovingTheLastServerDuringQuitCannotAuthorizeAnUpdateThatWasHeld() {
		using var app = new Fixture("Ask");
		using var window = app.Updater.Workers.OpenWindow();
		var offer = await StartAndMakeReadyAsync(app);
		app.Updater.InstallOnNextQuit(offer.Channel);
		ObserveWorker(window, 104);
		Assert.Null(app.Updater.Status.ReadyToInstall);
		var quit = app.Updater.ApplicationQuit;
		Assert.True(quit.Begin());

		window.Dispose();
		Assert.Equal(offer.Build, app.Updater.Status.DownloadedBuild);
		Assert.False(quit.Begin());
		Assert.Null(await quit.CompleteAfterAsync(Task.CompletedTask));
		Assert.Equal(DesktopInstallOnQuit.None, app.Updater.Status.InstallOnQuit);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task CleanExitDeliversAnInstallOnceAfterDisposalAndOnlyRestartRelaunches(bool restart) {
		using var app = new Fixture("Always");
		var offer = await StartAndMakeReadyAsync(app);
		var quit = app.Updater.ApplicationQuit;
		Assert.True(restart ? quit.Begin(offer) : quit.Begin());
		var disposing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var completion = quit.CompleteAfterAsync(disposing.Task);
		Assert.False(completion.IsCompleted);

		disposing.SetResult();
		var decision = Assert.IsType<DesktopInstallDecision>(await completion);
		Assert.Equal(offer.Build, decision.Archive.Release.Identity.Build);
		Assert.Equal(restart, decision.Relaunch);
		Assert.Null(await quit.CompleteAfterAsync(Task.CompletedTask));
	}

	[Fact]
	public async Task ProtectedInstallationKeepsItsOfferAndDisablesInstallationOnQuitUntilRetry() {
		using var app = new Fixture("Always");
		var offer = await StartAndMakeReadyAsync(app);
		using var temp = new TempDirectory("desktop-install-recovery");
		string installed = temp.CreateDirectory("Weavie");
		var layout = new DesktopInstallLayout(Installed.Platform);
		var recovery = DesktopInstallRecovery.ForProtectedLocation(installed, layout);

		Assert.False(app.Updater.SetInstallRecovery(offer with { Id = Guid.NewGuid() }, recovery));
		Assert.Null(app.Updater.Snapshot().InstallRecovery);
		Assert.True(app.Updater.SetInstallRecovery(offer, recovery));
		var blocked = app.Updater.Snapshot();
		Assert.Equal(offer, blocked.ReadyToInstall);
		Assert.Equal(installed, blocked.InstallRecovery?.Destination);
		Assert.Equal(DesktopUpdateStatus.ReleasePage, blocked.ManualReleaseUrl);
		Assert.Equal(nameof(DesktopInstallOnQuit.None), blocked.InstallOnQuit);
		Assert.Null(app.Updater.PreviewQuitUpdate());

		Assert.True(app.Updater.SetInstallRecovery(offer, recovery: null));
		Assert.Null(app.Updater.Snapshot().InstallRecovery);
		Assert.Equal(offer.Build, app.Updater.PreviewQuitUpdate()?.Release.Identity.Build);
	}

	[Fact]
	public async Task NativeRestartRechecksWorkAndDestinationBeforeInvokingQuit() {
		using var app = new Fixture("Always");
		using var temp = new TempDirectory("desktop-quit-recheck");
		string install = temp.CreateDirectory("Weavie");
		string executable = Path.Combine(install, "Weavie");
		var offer = await StartAndMakeReadyAsync(app);
		var ui = new ManualUiDispatcher(paused: true);
		var quit = app.Updater.ApplicationQuit;
		int quits = 0;
		quit.AttachRestart(ui, () => quits++, executable);
		DesktopRestartRisk[] risks = [];
		using var window = app.Updater.RestartRisks.Register(new("Window", ui, () => risks),
			_ => Task.FromResult(new DesktopRestartWindowProbe(_ => Task.FromResult(risks))));
		var approved = app.Updater.RestartRisks.CaptureLocal();
		List<DesktopRestartRejection> rejected = [];
		bool pageCurrent = true;
		var request = new DesktopConfirmedRestart(offer, approved, () => pageCurrent, rejected.Add);

		app.Updater.RequestRestart(request);
		pageCurrent = false;
		ui.RunPending();
		Assert.Empty(rejected);
		Assert.Equal(0, quits);
		pageCurrent = true;

		app.Updater.RequestRestart(request);
		ui.RunPending();
		Assert.False(Assert.Single(rejected).ReviewAgain);
		Assert.Equal(0, quits);

		File.WriteAllText(executable, "fixture");
		app.Updater.RequestRestart(request);
		risks = [new(new SessionAddress("slot", "incarnation"), "shell", 0, new("Window", "Session", "Terminal 1 is open"))];
		ui.RunPending();
		Assert.True(rejected.Last().ReviewAgain);
		Assert.Equal(0, quits);
		Assert.Null(await quit.CompleteAfterAsync(Task.CompletedTask));

		app.Updater.RequestRestart(request with { Work = app.Updater.RestartRisks.CaptureLocal() });
		Assert.Equal(0, quits);
		ui.RunPending();
		Assert.Equal(1, quits);
		Assert.True(Assert.IsType<DesktopInstallDecision>(await quit.CompleteAfterAsync(Task.CompletedTask)).Relaunch);
		Assert.Equal(new[] { install }, Directory.GetDirectories(temp.Path));
	}

	private static Task<DesktopInstallDecision?> FinishQuitAsync(DesktopUpdateCoordinator updater) {
		Assert.True(updater.ApplicationQuit.Begin());
		return updater.ApplicationQuit.CompleteAfterAsync(Task.CompletedTask);
	}

	private static Task<DesktopInstallDecision?> FinishRestartAsync(DesktopUpdateCoordinator updater, DesktopInstallOffer offer) {
		Assert.True(updater.ApplicationQuit.Begin(offer));
		return updater.ApplicationQuit.CompleteAfterAsync(Task.CompletedTask);
	}
}
