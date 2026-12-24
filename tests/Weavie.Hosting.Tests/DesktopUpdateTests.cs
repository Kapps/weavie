using System.Security.Authentication;
using System.Text;
using System.Text.Json;
using Sigstore;
using Weavie.Hosting.Desktop.Updates;
using Weavie.Hosting.Messaging;
using Xunit;

namespace Weavie.Hosting.Tests;

/// <summary>Finding, holding, downloading and installing desktop updates over a real unpacked copy.</summary>
public sealed class DesktopUpdateTests {
	[Theory]
	[InlineData(new int[0], 110, null)]
	[InlineData(new[] { 106, 108 }, 108, 110)]
	[InlineData(new[] { 107 }, 107, 110)]
	[InlineData(new[] { 109 }, 108, 110)]
	[InlineData(new[] { 104 }, null, 110)]
	public async Task StableTakesTheNewestBuildThatNoServerIsBehind(int[] servers, int? ready, int? held) {
		using var harness = new DesktopUpdateHarness();
		foreach (int build in new[] { 103, 106, 107, 108, 110 }) {
			harness.Publish(build);
		}

		harness.Publish(111, promoted: false);
		var window = harness.OpenWindow(() => []);
		for (int index = 0; index < servers.Length; index++) {
			harness.Updater.SetServer(window, new ServerBuild($"server-{index}", $"server-{index}", servers[index]));
		}

		var state = await harness.OpenAsync();
		Assert.Equal(ready, state.Ready?.Build);
		Assert.Equal(held, state.Held?.Build);
		Assert.True(state.Checked);
		Assert.Null(state.Failure);
	}

	[Fact]
	public async Task ChecksAgainEveryHour() {
		using var harness = new DesktopUpdateHarness();
		harness.Publish(106);
		Assert.Equal(106, (await harness.OpenAsync()).Ready?.Build);
		harness.Publish(107);
		harness.Time.Advance(TimeSpan.FromHours(1));
		while (harness.Updater.State.Ready?.Build != 107) {
			await Task.Delay(5);
		}
	}

	[Fact]
	public async Task AServerThatChangesReconsidersTheDownloadedBuildAtOnce() {
		using var harness = new DesktopUpdateHarness();
		var window = harness.OpenWindow(() => []);
		harness.Publish(106);
		harness.Publish(108);
		Assert.Equal(108, (await harness.OpenAsync()).Ready?.Build);

		harness.Updater.SetServer(window, new ServerBuild("remote:1", "devbox", 106));
		Assert.NotEqual(108, harness.Updater.State.Ready?.Build);
		var held = await harness.SettleAsync();
		Assert.Equal((106, 108), Builds(held));
		Assert.EndsWith($"/releases/tag/v{held.Ready!.Version}", DesktopUpdateFeature.ReleasePage(held));
		Assert.Equal(["devbox"], harness.Updater.State.Servers);

		harness.Updater.SetServer(window, new ServerBuild("remote:1", "devbox", null));
		Assert.Equal((108, null), Builds(await harness.SettleAsync()));
		Assert.Empty(harness.Updater.State.Servers);
	}

	[Theory]
	[InlineData("ignoreServerVersions = true", "stable")]
	[InlineData("channel = \"latest\"", "latest")]
	public async Task ServersHoldNothingWhenIgnoredOrOnLatest(string setting, string channel) {
		using var harness = new DesktopUpdateHarness(setting);
		harness.Publish(108, channel);
		harness.Updater.SetServer(harness.OpenWindow(() => []), new ServerBuild("remote:1", "devbox", 105));
		Assert.Equal((108, null), Builds(await harness.OpenAsync()));
	}

	[Fact]
	public async Task OffMakesNoRequestUntilAskedAndDownloadsOnlyWhenTold() {
		using var harness = new DesktopUpdateHarness("mode = \"off\"");
		harness.Publish(106);
		await harness.OpenAsync();
		harness.Updater.SetServer(harness.OpenWindow(() => []), new ServerBuild("remote:1", "devbox", 107));
		harness.Set("updates.ignoreServerVersions", true);
		await harness.SettleAsync();
		Assert.Equal(0, harness.Requests);

		await harness.Updater.CheckAsync(download: false);
		Assert.Equal((106, null), (harness.Updater.State.Available?.Build, harness.Updater.State.Ready));

		await harness.Updater.CheckAsync(download: true);
		Assert.Equal(106, (await harness.SettleAsync()).Ready?.Build);
		harness.Updater.InstallOnExit();
		Assert.Equal("build 104", harness.Read("Weavie"));
	}

	[Fact]
	public async Task AClosedWindowsServersStopCountingAtTheNextCheck() {
		using var harness = new DesktopUpdateHarness();
		harness.Publish(106);
		var window = harness.OpenWindow(() => []);
		harness.Updater.SetServer(window, new ServerBuild("remote:1", "devbox", 104));
		Assert.Equal((null, 106), Builds(await harness.OpenAsync()));

		// Quitting closes every window too, so closing one starts nothing.
		int requests = harness.Requests;
		harness.Updater.Remove(window);
		Assert.Equal((null, 106), Builds(await harness.SettleAsync()));
		Assert.Equal(requests, harness.Requests);
		await harness.Updater.CheckAsync(download: true);
		Assert.Equal((106, null), Builds(await harness.SettleAsync()));
	}

	[UnpackedCopyFact]
	public async Task OffOffersANewerBuildThanTheDownloadedOneAndMakesNoRequestOfItsOwn() {
		using var harness = new DesktopUpdateHarness("mode = \"off\"");
		harness.Publish(106);
		await harness.OpenAsync();
		await harness.Updater.CheckAsync(download: true);
		await harness.SettleAsync();

		int requests = harness.Requests;
		int reviews = 0;
		DesktopWindow? window = null;
		window = harness.OpenWindow(() => {
			if (++reviews == 2) {
				harness.Updater.SetServer(window!, new ServerBuild("remote:1", "devbox", 110));
			}

			return [];
		});
		await harness.Updater.RestartAsync(new RestartRequest(106, []));
		await harness.SettleAsync();
		Assert.Equal(requests, harness.Requests);

		harness.Publish(108);
		await harness.Updater.CheckAsync(download: false);
		Assert.Equal((108, null), (harness.Updater.State.Available?.Build, harness.Updater.State.Ready));
	}

	[Fact]
	public async Task AnUnsignedLatestReleaseIsAFailureAndNotUpToDate() {
		using var harness = new DesktopUpdateHarness("channel = \"latest\"");
		harness.Publish(106, "latest", signed: false);
		Assert.Contains("isn't signed", (await harness.OpenAsync()).Failure);
	}

	[Fact]
	public async Task AFailedTlsConnectionSaysWhyAndDoesNotBlameTheSignature() {
		using var harness = new DesktopUpdateHarness {
			Fault = new HttpRequestException(HttpRequestError.SecureConnectionError, "See inner exception.", new AuthenticationException("No common protocol.")),
		};
		Assert.Equal("Couldn't check for updates: No common protocol.", (await harness.OpenAsync()).Failure);

		using var http = new HttpClient(harness, disposeHandler: false);
		var bundle = SigstoreBundle.Deserialize(await File.ReadAllTextAsync(DesktopUpdateHarness.Fixture("attestation.json")));
		Assert.Same(harness.Fault, await Assert.ThrowsAsync<HttpRequestException>(
			() => ReleaseAttestation.VerifySignatureAsync(http, bundle, new string('0', 64), CancellationToken.None)));
	}

	[Fact]
	public async Task AStatementReadForOneChannelIsRefusedOnTheOther() {
		using var harness = new DesktopUpdateHarness("channel = \"latest\"");
		harness.Publish(106, "latest");
		Assert.Equal(106, (await harness.OpenAsync()).Ready?.Build);
		// The harness gives this release the same attestation asset, which is read only once.
		harness.Publish(106);
		harness.Set("updates.channel", "stable");
		Assert.Contains("the signed plan of latest", (await harness.SettleAsync()).Failure);
	}

	[Fact]
	public async Task ADownloadThatIsNotTheSignedOneIsRefused() {
		using var harness = new DesktopUpdateHarness("mode = \"always\"");
		harness.Publish(106, tampered: true);
		var state = await harness.OpenAsync();
		Assert.Null(state.Ready);
		Assert.Contains("doesn't match the signed release", state.Failure);
		Assert.Empty(Directory.EnumerateFiles(Path.Combine(harness.Root, ".weavie-update"), "weavie-*"));
		harness.Updater.InstallOnExit();
		Assert.Equal("build 104", harness.Read("Weavie"));
	}

	[UnpackedCopyFact]
	public async Task AlwaysReplacesOnlyShippedFilesAndReportsItOnce() {
		using var harness = new DesktopUpdateHarness("mode = \"always\"");
		harness.Publish(106, extra: "added.so");
		await harness.OpenAsync();
		// Unpacking a release by hand over an older one leaves files like this, which must not stop an update.
		File.WriteAllText(Path.Combine(harness.Root, "wwwroot", "index-old.js"), "from an older build");
		harness.Updater.InstallOnExit();

		Assert.Equal(0, harness.Successors);
		Assert.Equal(("build 106", "page 106"), (harness.Read("Weavie"), harness.Read("wwwroot/index.html")));
		Assert.Equal("new in 106", harness.Read("added.so"));
		Assert.False(File.Exists(Path.Combine(harness.Root, "dropped.so")));
		Assert.Equal("the user's", harness.Read("mine.txt"));
		if (!OperatingSystem.IsWindows()) {
			Assert.True(File.GetUnixFileMode(Path.Combine(harness.Root, "Weavie")).HasFlag(UnixFileMode.UserExecute));
		}

		Assert.Equal("build 104", harness.Read(".weavie-update/old/Weavie"));
		var next = harness.NewInstall();
		Assert.Equal(new UpdateOutcome(true, "Weavie updated to 0.1.106.106."), next.Settle());
		Assert.Null(next.Settle());
		Assert.Equal(["lock"], Directory.EnumerateFileSystemEntries(Path.Combine(harness.Root, ".weavie-update")).Select(Path.GetFileName).Except(["new"]));
	}

	[UnpackedCopyFact]
	public async Task AskInstallsOnQuitOnlyWhenToldAndForgetsWhenTheSettingsChange() {
		using var harness = new DesktopUpdateHarness();
		harness.Publish(106);
		await harness.OpenAsync();
		harness.Updater.InstallOnQuit(true);
		harness.Set("updates.mode", "off");
		Assert.False(harness.Updater.State.OnQuit);
		harness.Set("updates.mode", "ask");
		await harness.SettleAsync();

		// The choice follows a newer build that is ready by the time Weavie quits.
		harness.Updater.InstallOnQuit(true);
		harness.Publish(107);
		await harness.Updater.CheckAsync(download: true);
		Assert.True((await harness.SettleAsync()).OnQuit);
		harness.Updater.InstallOnExit();
		Assert.Equal("build 107", harness.Read("Weavie"));
		Assert.False(harness.NewInstall().OnQuit);
	}

	[Fact]
	public async Task InstallingOnQuitIsAskedAgainWhenNothingWasReadyForThatQuit() {
		using var harness = new DesktopUpdateHarness();
		harness.Publish(106);
		await harness.OpenAsync();
		harness.Updater.InstallOnQuit(true);
		harness.Updater.SetServer(harness.OpenWindow(() => []), new ServerBuild("remote:1", "devbox", 104));
		await harness.SettleAsync();
		harness.Updater.InstallOnExit();
		Assert.False(harness.Install.OnQuit);
	}

	[Fact]
	public async Task AnotherProcessFromTheSameCopyInstallsWhenItQuitsLast() {
		using var harness = new DesktopUpdateHarness();
		harness.Publish(106);
		await harness.OpenAsync();
		harness.Updater.InstallOnQuit(true);
		var other = harness.NewInstall();

		await Assert.ThrowsAsync<InvalidOperationException>(() => harness.Updater.RestartAsync(new RestartRequest(106, [])));
		harness.Updater.InstallOnExit();
		Assert.Equal("build 104", harness.Read("Weavie"));
		Assert.True(other.OnQuit);
		Assert.True(other.TryClaim());
	}

	[UnpackedCopyFact]
	public async Task RestartWaitsForTheUserToAcceptTheTargetAndEverythingItEnds() {
		using var harness = new DesktopUpdateHarness();
		harness.Publish(106);
		await harness.OpenAsync();
		List<RestartRisk> work = [new("weavie", "main", "working")];
		harness.OpenWindow(() => [.. work]);

		var review = await harness.Updater.RestartAsync(new RestartRequest(106, []));
		Assert.Equal((false, 106), (review.Restarting, review.Target.Build));
		Assert.Equal(work, review.Risks);

		RestartRisk[] accepted = [.. work];
		work.Add(new RestartRisk("weavie", "main", "terminal"));
		Assert.False((await harness.Updater.RestartAsync(new RestartRequest(106, accepted))).Restarting);
		Assert.False((await harness.Updater.RestartAsync(new RestartRequest(105, work))).Restarting);
		Assert.Equal(0, harness.Quits);

		Assert.True((await harness.Updater.RestartAsync(new RestartRequest(106, work))).Restarting);
		Assert.Equal(1, harness.Quits);
		Assert.Equal("build 104", harness.Read("Weavie"));
	}

	[UnpackedCopyFact]
	public async Task QuittingWhileARestartPreparesWaitsForItAndInstallsTheWholeUpdate() {
		using var harness = new DesktopUpdateHarness("mode = \"always\"");
		harness.Publish(106);
		await harness.OpenAsync();
		using var unpacked = new ManualResetEventSlim();
		using var proceed = new ManualResetEventSlim();
		int reviews = 0;
		harness.OpenWindow(() => {
			// The restart reviews once before it unpacks and once after.
			if (++reviews == 2) {
				unpacked.Set();
				proceed.Wait();
			}

			return [];
		});

		var restart = harness.Updater.RestartAsync(new RestartRequest(106, []));
		unpacked.Wait();
		Assert.Equal(UpdateWork.Preparing, harness.Updater.State.Work);
		await Assert.ThrowsAsync<InvalidOperationException>(() => harness.Updater.RestartAsync(new RestartRequest(106, [])));
		var exit = RunUntilItWaits(harness.Updater.InstallOnExit);
		Assert.Equal("build 104", harness.Read("Weavie"));
		proceed.Set();
		exit.Join();

		Assert.False((await restart).Restarting);
		Assert.Equal(0, harness.Quits);
		Assert.Equal(("build 106", "page 106"), (harness.Read("Weavie"), harness.Read("wwwroot/index.html")));
		Assert.Contains("weavie-files.txt", harness.Read("weavie-files.txt"));
	}

	[Fact]
	public void ACopyStartedWhileItIsBeingReplacedWaitsAndKnowsItIsSuperseded() {
		using var harness = new DesktopUpdateHarness();
		using var beside = harness.NewInstall();
		Assert.False(beside.Superseded);
		beside.Dispose();

		Assert.True(harness.Install.TryClaim());
		Assert.False(beside.TryClaim());
		DesktopInstall? late = null;
		var start = RunUntilItWaits(() => late = harness.NewInstall());
		Assert.Null(late);
		harness.Install.Dispose();
		start.Join();
		Assert.True(late!.Superseded);
		Assert.Null(late.Blocked);
		late.Dispose();
	}

	[UnpackedCopyFact]
	public void OnlyTheShippedAppUpdatesItselfAndKeepsItsFolderPrivate() {
		using var harness = new DesktopUpdateHarness();
		string other = Path.Combine(harness.Root, "Other");
		File.Copy(Path.Combine(harness.Root, "Weavie"), other);
		using (var renamed = new DesktopInstall(other)) {
			Assert.Equal("This copy of Weavie can't update itself. Download a new one.", renamed.Blocked);
		}

		if (!OperatingSystem.IsWindows()) {
			File.Delete(other);
			File.CreateSymbolicLink(other, "/bin/sh");
			using var ownedByRoot = new DesktopInstall(other);
			Assert.Contains("Move it to a folder", ownedByRoot.Blocked);
			Assert.Equal(
				UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
				File.GetUnixFileMode(Path.Combine(harness.Root, ".weavie-update")));
		}
	}

	[Fact]
	public async Task AnUnreadableOutcomeIsReportedOnceAndStopsNothing() {
		using var harness = new DesktopUpdateHarness();
		harness.Publish(106);
		File.WriteAllText(Path.Combine(harness.Root, ".weavie-update", "outcome.json"), "");
		Assert.Throws<JsonException>(harness.Updater.Open);
		Assert.Equal(106, (await harness.SettleAsync()).Ready?.Build);
		Assert.Null(harness.NewInstall().Settle());
	}

	[UnpackedCopyFact]
	public async Task AFailedReplacementPutsEveryFileBackAndSaysSo() {
		using var harness = new DesktopUpdateHarness("mode = \"always\"");
		harness.Publish(106);
		await harness.OpenAsync();
		// The folder can't move, so the swap fails after the entry before it moved.
		string folder = Path.Combine(harness.Root, "wwwroot");
		if (OperatingSystem.IsWindows()) {
			using var open = File.OpenRead(Path.Combine(folder, "index.html"));
			harness.Updater.InstallOnExit();
		} else {
			var mode = File.GetUnixFileMode(folder);
			File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserExecute);
			harness.Updater.InstallOnExit();
			File.SetUnixFileMode(folder, mode);
		}

		Assert.Equal(("build 104", "page 104"), (harness.Read("Weavie"), harness.Read("wwwroot/index.html")));
		string stuck = Path.Combine(harness.Root, ".weavie-update", "old", "stuck");
		File.WriteAllText(stuck, "a file that couldn't be put back");
		var outcome = harness.NewInstall().Settle();
		Assert.False(outcome!.Installed);
		Assert.True(File.Exists(stuck));
		Assert.StartsWith("Weavie couldn't install 0.1.106.106: ", outcome.Message);
	}

	[UnpackedCopyFact]
	public async Task AFileInTheWayStopsTheInstallWhileEverythingStillRuns() {
		using var harness = new DesktopUpdateHarness("mode = \"always\"");
		harness.Publish(106, extra: "mine.txt");
		await harness.OpenAsync();
		harness.OpenWindow(() => []);
		var refusal = await Assert.ThrowsAsync<IOException>(() => harness.Updater.RestartAsync(new RestartRequest(106, [])));
		Assert.Contains("mine.txt isn't part of Weavie", refusal.Message);
		Assert.Equal(0, harness.Quits);
		Assert.Equal((106, refusal.Message), (harness.Updater.State.Ready?.Build, harness.Updater.State.Failure));

		harness.Updater.InstallOnExit();
		Assert.Equal(("build 104", "the user's"), (harness.Read("Weavie"), harness.Read("mine.txt")));
		Assert.Contains("mine.txt isn't part of Weavie", harness.NewInstall().Settle()!.Message);
	}

	[UnpackedCopyFact]
	public async Task ADamagedDownloadIsFetchedAgain() {
		using var harness = new DesktopUpdateHarness();
		harness.Publish(106);
		await harness.OpenAsync();
		harness.OpenWindow(() => []);
		File.WriteAllText(Directory.EnumerateFiles(Path.Combine(harness.Root, ".weavie-update"), "weavie-*").Single(), "damaged");
		await Assert.ThrowsAsync<InvalidDataException>(() => harness.Updater.RestartAsync(new RestartRequest(106, [])));
		Assert.Equal((106, null), (harness.Updater.State.Available?.Build, harness.Updater.State.Ready));

		await harness.Updater.CheckAsync(download: true);
		await harness.SettleAsync();
		Assert.True((await harness.Updater.RestartAsync(new RestartRequest(106, []))).Restarting);
	}

	[Fact]
	public async Task OnlyTheReleaseWorkflowsOwnSignatureIsAccepted() {
		string json = await File.ReadAllTextAsync(DesktopUpdateHarness.Fixture("attestation.json"));
		var trust = new InMemoryTrustRootProvider(TrustedRoot.Deserialize(await File.ReadAllTextAsync(DesktopUpdateHarness.Fixture("trusted-root.json"))));
		const string signer = "https://github.com/Kapps/weavie/.github/workflows/probe.yml@refs/heads/tmp/desktop-update-probe";
		Task<(ReleasePlan Plan, string Sha256)> Read(string bundle, string workflow) => ReleaseAttestation.ReadAsync(
			bundle, "weavie-win-x64.", (signed, sha256, ct) => ReleaseAttestation.VerifySignatureAsync(signed, sha256, trust, workflow, ct), CancellationToken.None);

		var (plan, sha256) = await Read(json, signer);
		Assert.Equal(new ReleasePlan(106, "0.1.0", "stable"), plan);
		Assert.Equal("8961abc7d0e0b1cff06732193a68d3b70391a4d3fca988bc970e54980888a633", sha256);

		await Assert.ThrowsAsync<InvalidDataException>(() => Read(json, signer.Replace("probe.yml", "release.yml")));
		// The library would check the message's signature here and never the statement's.
		string twice = json.Replace("\"dsseEnvelope\":", "\"messageSignature\":{},\"dsseEnvelope\":");
		await Assert.ThrowsAsync<InvalidDataException>(() => ReleaseAttestation.ReadAsync(twice, "weavie-win-x64.", (_, _, _) => Task.CompletedTask, CancellationToken.None));
		string payload = JsonDocument.Parse(json).RootElement.GetProperty("dsseEnvelope").GetProperty("payload").GetString()!;
		string forged = Convert.ToBase64String(Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(Convert.FromBase64String(payload)).Replace("\"build\":106", "\"build\":107")));
		await Assert.ThrowsAsync<InvalidDataException>(() => Read(json.Replace(payload, forged), signer));
	}

	private static Thread RunUntilItWaits(Action action) {
		var thread = new Thread(() => action());
		thread.Start();
		SpinWait.SpinUntil(() => thread.ThreadState.HasFlag(ThreadState.WaitSleepJoin));
		return thread;
	}

	private static (int? Ready, int? Held) Builds(DesktopUpdateState state) => (state.Ready?.Build, state.Held?.Build);
}

/// <summary>A test that installs. macOS swaps a signed bundle instead, which <c>e2e/desktop/update.spec.ts</c> covers.</summary>
internal sealed class UnpackedCopyFactAttribute : FactAttribute {
	public UnpackedCopyFactAttribute() {
		if (OperatingSystem.IsMacOS()) {
			Skip = "macOS installs a signed bundle.";
		}
	}
}
