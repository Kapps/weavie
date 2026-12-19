using System.Text.Json;
using System.Threading.Channels;
using Weavie.Core.Configuration;
using Weavie.Hosting.Desktop;
using Xunit;

namespace Weavie.Hosting.Tests;

public sealed partial class DesktopUpdateDownloadTests {
	private static readonly DesktopPackageIdentity Installed = new("stable", "1.2.3", 104, "linux-x64", new string('a', 40));

	[Fact]
	public async Task TurningOffRetiresAnAutomaticTransferAndRequiresASeparateExplicitDownload() {
		using var app = new Fixture("Ask");
		app.Updater.Start();
		var old = await app.Source.NextAsync();

		app.Set(DesktopUpdateSettings.Mode, "Off");
		Assert.True(old.Cancellation.IsCancellationRequested);
		Assert.Null(app.Updater.Status.DownloadingBuild);
		Assert.Null(app.Updater.Downloaded);
		old.Complete();

		var check = await app.Updater.CheckAsync(CancellationToken.None);
		Assert.Equal(106, check.Selection.Build);
		Assert.Null(app.Updater.Status.DownloadingBuild);
		Assert.Equal(1, app.Source.Transfers);
		await Assert.ThrowsAsync<InvalidOperationException>(() => app.Updater.DownloadAsync(DesktopUpdateChannel.Stable, 108, CancellationToken.None));

		var manual = app.Updater.DownloadAsync(DesktopUpdateChannel.Stable, 106, CancellationToken.None);
		var requested = await app.Source.NextAsync();
		Assert.Equal(106, requested.Candidate.Identity.Build);
		Assert.Null(app.Updater.Downloaded);
		requested.Complete();
		Assert.Equal(106, (await manual).DownloadedBuild);
		Assert.Equal(DesktopUpdateMode.Off, app.Updater.Preferences.Mode);
	}

	[Fact]
	public async Task ChannelSwitchPreventsALateDownloadFromBecomingReady() {
		using var app = new Fixture("Always");
		app.Updater.Start();
		var old = await app.Source.NextAsync();
		app.Source.Offer(108);
		app.Set(DesktopUpdateSettings.Channel, "Latest");
		Assert.True(old.Cancellation.IsCancellationRequested);
		Assert.Null(app.Updater.Downloaded);
		old.Complete();

		var latest = await app.Source.NextAsync();
		Assert.Equal("latest", latest.Candidate.Identity.Channel);
		Assert.Equal(108, latest.Candidate.Identity.Build);
		Assert.Null(app.Updater.Downloaded);
		latest.Complete();
		await Wait.UntilAsync(() => app.Updater.Status.DownloadedBuild == 108);
	}

	[Fact]
	public async Task ANewServerHoldCancelsAnIneligibleTransferAndReselectsFromTheVerifiedCatalog() {
		using var app = new Fixture("Ask");
		using var window = app.Updater.Workers.OpenWindow();
		app.Updater.Start();
		var old = await app.Source.NextAsync();
		ObserveWorker(window, 104);
		Assert.True(old.Cancellation.IsCancellationRequested);
		Assert.Equal(DesktopUpdatePhase.Waiting, app.Updater.Status.Phase);
		old.Complete();
		Assert.Null(app.Updater.Downloaded);

		ObserveWorker(window, 106);
		var eligible = await app.Source.NextAsync();
		Assert.Equal(1, app.Source.Checks);
		Assert.Null(app.Updater.Downloaded);
		eligible.Complete();
		await Wait.UntilAsync(() => app.Updater.Status.DownloadedBuild == 106);
	}

	[Fact]
	public async Task ANewerOfferSupersedesTheActiveTransferAndKeepsThePreviouslyVerifiedArchive() {
		using var app = new Fixture("Ask");
		app.Updater.Start();
		var first = await app.Source.NextAsync();
		first.Complete();
		await Wait.UntilAsync(() => app.Updater.Status.DownloadedBuild == 106);
		app.Source.Offer(108);
		await app.Updater.CheckAsync(CancellationToken.None);
		var superseded = await app.Source.NextAsync();

		app.Source.Offer(110);
		await app.Updater.CheckAsync(CancellationToken.None);
		await Wait.UntilAsync(() => superseded.Cancellation.IsCancellationRequested);
		Assert.Equal(106, app.Updater.Status.DownloadedBuild);
		superseded.Complete();
		var newest = await app.Source.NextAsync();
		Assert.Equal(110, newest.Candidate.Identity.Build);
		Assert.Equal(106, app.Updater.Status.DownloadedBuild);
		newest.Complete();
		await Wait.UntilAsync(() => app.Updater.Status.DownloadedBuild == 110);
	}

	[Fact]
	public async Task LatestMovementRediscoversOnceAndReportsASecondMoveAsAFailure() {
		using var app = new Fixture("Ask");
		app.Set(DesktopUpdateSettings.Channel, "Latest");
		app.Updater.Start();
		var old = await app.Source.NextAsync();
		app.Source.Offer(108);
		old.Reply.SetException(new DesktopLatestMovedException());

		var next = await app.Source.NextAsync();
		Assert.Equal(108, next.Candidate.Identity.Build);
		Assert.Equal(2, app.Source.Checks);
		Assert.Null(app.Updater.Downloaded);
		next.Reply.SetException(new DesktopLatestMovedException());
		await Wait.UntilAsync(() => app.Updater.Status.DownloadError is not null);
		Assert.Contains("Latest moved", app.Updater.Status.DownloadError, StringComparison.Ordinal);
		Assert.Equal(DesktopUpdateStatus.ReleasePage, app.Updater.Status.ManualReleaseUrl);
		Assert.Equal(2, app.Source.Checks);
	}

	private static void ObserveWorker(DesktopWorkerObservations.Window window, int build) {
		const string backend = "remote:atlas";
		window.Report(new DesktopWorkerReport(backend, "opening", null));
		window.Report(new DesktopWorkerReport(backend, "catalog", new DesktopWorkerCatalog($"worker-{build}", $"1.2.3.{build}", true)));
	}

	private static DesktopReleaseCandidate Candidate(DesktopUpdateChannel channel, int build) {
		var identity = Installed with { Channel = channel == DesktopUpdateChannel.Stable ? "stable" : "latest", Build = build, Version = $"1.2.{build}" };
		return new DesktopReleaseCandidate(build, identity, new DesktopReleaseArchive(build, "weavie-linux-x64.tar.gz", 1, new string('a', 64)),
			new DesktopReleaseEvidence(BitConverter.GetBytes(build), ReadOnlyMemory<byte>.Empty));
	}

	private sealed class Fixture : IDisposable {
		private readonly TempDirectory _temp = new("desktop-download-policy");
		private readonly SettingsStore _settings;

		internal Fixture(string mode) {
			var registry = CoreSettings.CreateRegistry();
			DesktopUpdateSettings.Register(registry, Installed);
			_settings = CoreSettings.CreateStore(registry, _temp.Combine("settings.toml"), enableWatcher: false);
			Set(DesktopUpdateSettings.Mode, mode);
			Updater = new DesktopUpdateCoordinator(Installed, _settings, new ManualTimeProvider(), Source);
		}

		internal DesktopUpdateCoordinator Updater { get; }
		internal ReleaseSource Source { get; } = new();
		internal HostServices CreateHostServices() => TestHost.IsolatedServices((_settings, Updater));
		internal void Set(string key, string value) => _settings.Set(key, JsonSerializer.SerializeToElement(value));
		internal void Set(string key, bool value) => _settings.Set(key, JsonSerializer.SerializeToElement(value));
		internal SettingsStore ReopenSettings() => CoreSettings.CreateStore(_settings.Registry, _settings.FilePath, enableWatcher: false);

		public void Dispose() {
			Updater.Dispose();
			_settings.Dispose();
			_temp.Dispose();
		}
	}

	private sealed class ReleaseSource : IDesktopReleaseSource {
		private readonly Channel<Transfer> _downloads = Channel.CreateUnbounded<Transfer>();
		private int _head = 106;
		private int _checks;
		private int _transfers;
		internal int Checks => Volatile.Read(ref _checks);
		internal int Transfers => Volatile.Read(ref _transfers);

		internal void Offer(int build) => Volatile.Write(ref _head, build);
		internal Task<Transfer> NextAsync() => _downloads.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));

		public Task<DesktopReleaseCatalog> ReadAsync(DesktopUpdateChannel channel, string platform, CancellationToken cancellationToken) {
			cancellationToken.ThrowIfCancellationRequested();
			Interlocked.Increment(ref _checks);
			int head = Volatile.Read(ref _head);
			var history = channel == DesktopUpdateChannel.Latest ? [] : Enumerable.Range(106, head - 106)
				.Select(build => new DesktopHistoryEntry($"v1.2.{build}", build, Candidate(channel, build).Evidence.ManifestSha256));
			return Task.FromResult(new DesktopReleaseCatalog(channel, Candidate(channel, head), [.. history]));
		}

		public Task<DesktopDownloadedArchive> DownloadAsync(DesktopReleaseCatalog catalog, int build, CancellationToken cancellationToken) {
			cancellationToken.ThrowIfCancellationRequested();
			Interlocked.Increment(ref _transfers);
			var transfer = new Transfer(Candidate(catalog.Channel, build), cancellationToken);
			_downloads.Writer.TryWrite(transfer);
			return transfer.Reply.Task;
		}

		public void Dispose() => _downloads.Writer.TryComplete();
	}

	private sealed record Transfer(DesktopReleaseCandidate Candidate, CancellationToken Cancellation) {
		internal TaskCompletionSource<DesktopDownloadedArchive> Reply { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
		internal void Complete() => Reply.SetResult(new DesktopDownloadedArchive(Candidate, $"{Candidate.Identity.Build}.archive"));
	}
}
