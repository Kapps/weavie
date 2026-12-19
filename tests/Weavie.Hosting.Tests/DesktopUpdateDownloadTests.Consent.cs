using Weavie.Hosting.Desktop;
using Xunit;

namespace Weavie.Hosting.Tests;

public sealed partial class DesktopUpdateDownloadTests {
	[Fact]
	public async Task DismissingTheReadyOfferKeepsItReadyWithNoConsentToQuit() {
		using var app = new Fixture("Ask");
		var ready = await StartAndMakeReadyAsync(app);

		Assert.Equal(DesktopInstallOnQuit.None, app.Updater.Status.InstallOnQuit);
		Assert.Null(app.Updater.PreviewQuitUpdate());
		Assert.Null(await FinishQuitAsync(app.Updater));
		Assert.Equal(ready, app.Updater.Status.ReadyToInstall);
		Assert.Equal(DesktopUpdateMode.Ask, app.Updater.Preferences.Mode);
	}

	[Theory]
	[InlineData(false, 106)]
	[InlineData(true, 108)]
	public async Task NextQuitPicksTheNewestEligibleVerifiedDownloadWithoutWaiting(bool newerReady, int expected) {
		using var app = new Fixture("Ask");
		var first = await StartAndMakeReadyAsync(app);
		app.Updater.InstallOnNextQuit(first.Channel);
		Assert.Equal(DesktopInstallOnQuit.Once, app.Updater.Status.InstallOnQuit);
		Assert.Equal(106, app.Updater.PreviewQuitUpdate()?.Release.Identity.Build);

		app.Source.Offer(108);
		await app.Updater.CheckAsync(CancellationToken.None);
		var newer = await app.Source.NextAsync();
		if (newerReady) {
			newer.Complete();
			await Wait.UntilAsync(() => app.Updater.Status.DownloadedBuild == 108);
		}

		var decision = Assert.IsType<DesktopInstallDecision>(await FinishQuitAsync(app.Updater));
		Assert.Equal(expected, decision.Archive.Release.Identity.Build);
		Assert.False(decision.Relaunch);
		Assert.Equal(DesktopInstallOnQuit.None, app.Updater.Status.InstallOnQuit);
		Assert.Null(app.Updater.PreviewQuitUpdate());
		Assert.Equal(2, app.Source.Checks);
		Assert.Equal(2, app.Source.Transfers);
		if (!newerReady) {
			newer.Complete();
		}
	}

	[Fact]
	public async Task CancellingQuitLeavesConsentArmedAndAnActualQuitWithoutAnEligibleBuildConsumesIt() {
		using var app = new Fixture("Ask");
		using var window = app.Updater.Workers.OpenWindow();
		var ready = await StartAndMakeReadyAsync(app);

		app.Updater.InstallOnNextQuit(ready.Channel);
		Assert.NotNull(app.Updater.PreviewQuitUpdate());
		Assert.Equal(DesktopInstallOnQuit.Once, app.Updater.Status.InstallOnQuit);
		using var settings = app.ReopenSettings();
		using var reopened = new DesktopUpdateCoordinator(Installed, settings, new ManualTimeProvider(), new ReleaseSource());
		Assert.Equal(DesktopInstallOnQuit.None, reopened.Status.InstallOnQuit);

		ObserveWorker(window, 104);
		Assert.Null(app.Updater.PreviewQuitUpdate());
		Assert.Equal(DesktopInstallOnQuit.Once, app.Updater.Status.InstallOnQuit);
		Assert.Null(await FinishQuitAsync(app.Updater));
		Assert.Equal(DesktopInstallOnQuit.None, app.Updater.Status.InstallOnQuit);

		window.Dispose();
		Assert.Equal(106, app.Updater.Status.DownloadedBuild);
		Assert.Null(app.Updater.PreviewQuitUpdate());
		Assert.Equal(1, app.Source.Transfers);
	}

	[Fact]
	public async Task FallingCeilingSelectsAnEarlierVerifiedStableArchiveAndFreezesThatDecisionForQuit() {
		using var app = new Fixture("Always");
		using var window = app.Updater.Workers.OpenWindow();
		var first = await StartAndMakeReadyAsync(app);
		app.Source.Offer(108);
		await app.Updater.CheckAsync(CancellationToken.None);
		await CompleteNextDownloadAsync(app);

		ObserveWorker(window, 106);
		Assert.Equal(first.Build, app.Updater.Status.ReadyToInstall?.Build);
		Assert.Throws<InvalidOperationException>(() => app.Updater.ValidateRestartOffer(first));
		Assert.True(app.Updater.ApplicationQuit.Begin());
		window.Dispose();
		var decision = Assert.IsType<DesktopInstallDecision>(await app.Updater.ApplicationQuit.CompleteAfterAsync(Task.CompletedTask));

		Assert.Equal(108, app.Updater.Status.DownloadedBuild);
		Assert.Equal(106, decision.Archive.Release.Identity.Build);
		Assert.False(decision.Relaunch);
		Assert.Equal(2, app.Source.Transfers);
	}

	[Fact]
	public async Task AlwaysPersistsAndLeavingItStopsAutomaticInstallationWithoutDiscardingReadyBytes() {
		using var app = new Fixture("Ask");
		var offer = await StartAndMakeReadyAsync(app);
		app.Set(DesktopUpdateSettings.Mode, "Always");
		Assert.Equal(DesktopInstallOnQuit.Always, app.Updater.Status.InstallOnQuit);
		Assert.Equal(offer.Build, app.Updater.PreviewQuitUpdate()?.Release.Identity.Build);

		using var settings = app.ReopenSettings();
		using var reopened = new DesktopUpdateCoordinator(Installed, settings, new ManualTimeProvider(), new ReleaseSource());
		Assert.Equal(DesktopInstallOnQuit.Always, reopened.Status.InstallOnQuit);
		Assert.Null(reopened.PreviewQuitUpdate());

		app.Set(DesktopUpdateSettings.Mode, "Ask");
		Assert.Equal(offer, app.Updater.Status.ReadyToInstall);
		Assert.Null(await FinishQuitAsync(app.Updater));
	}

	[Fact]
	public async Task OffRequiresAnExplicitDownloadAndOnlyTheExactReadyOfferCanRestart() {
		using var app = new Fixture("Off");
		app.Updater.Start();
		var result = await app.Updater.CheckAsync(CancellationToken.None);
		Assert.Equal(106, result.Selection.Build);
		Assert.Null(app.Updater.Status.ReadyToInstall);

		var pending = app.Updater.DownloadAsync(result.Channel, 106, CancellationToken.None);
		var requested = await app.Source.NextAsync();
		requested.Complete();
		var offer = Assert.IsType<DesktopInstallOffer>((await pending).ReadyToInstall);
		Assert.Throws<InvalidOperationException>(() => app.Updater.InstallOnNextQuit(offer.Channel));
		Assert.Null(app.Updater.PreviewQuitUpdate());
		Assert.Throws<InvalidOperationException>(() => app.Updater.ValidateRestartOffer(offer with { Id = Guid.NewGuid() }));
		Assert.Throws<InvalidOperationException>(() => app.Updater.ValidateRestartOffer(offer with { Build = 108 }));
		app.Updater.ValidateRestartOffer(offer);
		Assert.Equal(DesktopUpdateMode.Off, app.Updater.Preferences.Mode);

		var explicitDecision = Assert.IsType<DesktopInstallDecision>(await FinishRestartAsync(app.Updater, offer));
		Assert.True(explicitDecision.Relaunch);
		Assert.Equal(106, explicitDecision.Archive.Release.Identity.Build);
		Assert.Equal(DesktopUpdateMode.Off, app.Updater.Preferences.Mode);
		Assert.Equal(1, app.Source.Checks);
		Assert.Equal(1, app.Source.Transfers);
	}

	[Theory]
	[InlineData("updates.mode", "Off")]
	[InlineData("updates.channel", "Latest")]
	public async Task TurningOffOrSwitchingChannelRevokesOneTimeConsentAndAnOpenRestartOffer(string key, string value) {
		using var app = new Fixture("Ask");
		var old = await StartAndMakeReadyAsync(app);
		app.Updater.InstallOnNextQuit(old.Channel);

		app.Set(key, value);
		Assert.Equal(DesktopInstallOnQuit.None, app.Updater.Status.InstallOnQuit);
		Assert.Throws<InvalidOperationException>(() => app.Updater.ValidateRestartOffer(old));
		if (value == "Latest") {
			await CompleteNextDownloadAsync(app);
		} else {
			var check = await app.Updater.CheckAsync(CancellationToken.None);
			var downloading = app.Updater.DownloadAsync(check.Channel, 106, CancellationToken.None);
			(await app.Source.NextAsync()).Complete();
			await downloading;
		}

		Assert.NotEqual(old.Id, app.Updater.Status.ReadyToInstall?.Id);
		Assert.Null(await FinishQuitAsync(app.Updater));
		Assert.Throws<InvalidOperationException>(() => app.Updater.ValidateRestartOffer(old));
	}

	[Fact]
	public async Task TurningOffTheServerOverrideWithholdsAnIneligibleArchiveAtQuit() {
		using var app = new Fixture("Always");
		using var window = app.Updater.Workers.OpenWindow();
		ObserveWorker(window, 104);
		app.Set(DesktopUpdateSettings.IgnoreServerVersions, true);
		var offer = await StartAndMakeReadyAsync(app);

		app.Set(DesktopUpdateSettings.IgnoreServerVersions, false);
		Assert.Null(await FinishQuitAsync(app.Updater));
		Assert.Throws<InvalidOperationException>(() => app.Updater.ValidateRestartOffer(offer));
		Assert.Equal(104, app.Updater.Status.Selection.WorkerCeiling);
		Assert.Equal(1, app.Source.Transfers);
	}

	[Fact]
	public async Task RestartRequiresFreshConfirmationWhenTheReadyBuildChanges() {
		using var app = new Fixture("Ask");
		var first = await StartAndMakeReadyAsync(app);
		app.Source.Offer(108);
		await app.Updater.CheckAsync(CancellationToken.None);
		var second = await CompleteNextDownloadAsync(app);

		Assert.Throws<InvalidOperationException>(() => app.Updater.ValidateRestartOffer(first));
		var decision = Assert.IsType<DesktopInstallDecision>(await FinishRestartAsync(app.Updater, second));
		Assert.True(decision.Relaunch);
		Assert.Equal(108, decision.Archive.Release.Identity.Build);
	}

	[Fact]
	public async Task LatestCannotInstallThePreviousRollingBuildWhileItsReplacementDownloads() {
		using var app = new Fixture("Always");
		app.Set(DesktopUpdateSettings.Channel, "Latest");
		var first = await StartAndMakeReadyAsync(app);
		app.Source.Offer(108);
		await app.Updater.CheckAsync(CancellationToken.None);
		var next = await app.Source.NextAsync();

		Assert.Null(app.Updater.Status.ReadyToInstall);
		Assert.Null(await FinishQuitAsync(app.Updater));
		Assert.Throws<InvalidOperationException>(() => app.Updater.ValidateRestartOffer(first));
		next.Complete();
	}

	private static Task<DesktopInstallOffer> StartAndMakeReadyAsync(Fixture app) {
		app.Updater.Start();
		return CompleteNextDownloadAsync(app);
	}

	private static async Task<DesktopInstallOffer> CompleteNextDownloadAsync(Fixture app) {
		var pending = await app.Source.NextAsync();
		pending.Complete();
		await Wait.UntilAsync(() => app.Updater.Status.DownloadedBuild == pending.Candidate.Identity.Build);
		return Assert.IsType<DesktopInstallOffer>(app.Updater.Status.ReadyToInstall);
	}
}
