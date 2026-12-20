using System.Text.Json;
using System.Threading.Channels;
using Weavie.Core.Configuration;
using Weavie.Hosting.Desktop;
using Xunit;

namespace Weavie.Hosting.Tests;

public sealed class DesktopUpdateSchedulingTests {
	private const string Worker = "remote:atlas";
	private static readonly DesktopPackageIdentity Installed = new("stable", "1.2.3", 104, "linux-x64", new string('a', 40));

	[Theory]
	[InlineData("Ask")]
	[InlineData("Always")]
	public async Task StartsOnceAndChecksEveryHourAcrossWindows(string mode) {
		using var app = new Fixture(mode);
		using var first = app.Coordinator.Workers.OpenWindow();
		app.Coordinator.Start();
		using var second = app.Coordinator.Workers.OpenWindow();
		app.Coordinator.Start();
		var launch = await app.Discovery.NextAsync();
		Assert.Equal(ManualTimeProvider.Epoch, launch.At);
		Assert.Equal(Installed.Platform, launch.Platform);
		launch.Publish(104);
		await Wait.UntilAsync(() => app.Coordinator.Status.Phase == DesktopUpdatePhase.UpToDate);

		app.Clock.Advance(TimeSpan.FromMinutes(59));
		Assert.Equal(1, app.Discovery.Count);
		app.Clock.Advance(TimeSpan.FromMinutes(1));
		var hourly = await app.Discovery.NextAsync();
		Assert.Equal(ManualTimeProvider.Epoch.AddHours(1), hourly.At);
		Assert.Equal(2, app.Discovery.Count);
		hourly.Publish(106);
		await Wait.UntilAsync(() => app.Coordinator.Status.Selection.Build == 106);
		first.Dispose();

		app.Clock.Advance(TimeSpan.FromHours(1));
		var secondHour = await app.Discovery.NextAsync();
		Assert.Equal(ManualTimeProvider.Epoch.AddHours(2), secondHour.At);
		secondHour.Publish(108);
		await Wait.UntilAsync(() => app.Coordinator.Status.Selection.Build == 108);
		Assert.Equal(3, app.Discovery.Count);
	}

	[Fact]
	public async Task ManualChecksJoinOneInFlightDiscovery() {
		using var app = new Fixture("Ask");
		app.Coordinator.Start();
		var launch = await app.Discovery.NextAsync();
		var first = app.Coordinator.CheckAsync(CancellationToken.None);
		var second = app.Coordinator.CheckAsync(CancellationToken.None);
		Assert.True(app.Coordinator.Status.IsChecking);
		Assert.Equal(1, app.Discovery.Count);

		launch.Publish(106);

		Assert.Equal(DesktopUpdatePhase.Available, (await first).Phase);
		Assert.Equal(await first, await second);
		Assert.Equal(106, (await second).Selection.Build);
		Assert.Equal(1, app.Discovery.Count);
	}

	[Fact]
	public async Task WaitsForTheFirstCatalogAndReleasesAHoldImmediatelyWhenTheWorkerUpdates() {
		using var app = new Fixture("Ask");
		using var window = app.Coordinator.Workers.OpenWindow();
		window.Report(new DesktopWorkerReport(Worker, "opening", null));
		app.Coordinator.Start();
		var launch = await app.Discovery.NextAsync();
		launch.Publish(110, [new DesktopHistoryEntry("v1.2.4", 108, new string('b', 64))]);
		await Wait.UntilAsync(() => !app.Coordinator.Status.IsChecking);
		Assert.Equal(DesktopUpdatePhase.Waiting, app.Coordinator.Status.Phase);
		Assert.Contains("report their loaded sessions", app.Coordinator.Status.Detail, StringComparison.Ordinal);
		Assert.Null(app.Coordinator.Status.Selection.Build);

		Catalog(window, 104);
		Assert.Equal(DesktopUpdatePhase.Waiting, app.Coordinator.Status.Phase);
		Assert.Equal(104, app.Coordinator.Status.Selection.WorkerCeiling);
		window.Report(new DesktopWorkerReport(Worker, "dropped", null));
		Assert.Equal(104, app.Coordinator.Status.Selection.WorkerCeiling);
		window.Report(new DesktopWorkerReport(Worker, "opening", null));
		Catalog(window, 108);

		Assert.Equal(DesktopUpdatePhase.Available, app.Coordinator.Status.Phase);
		Assert.Equal(108, app.Coordinator.Status.Selection.Build);
		Assert.Equal(ManualTimeProvider.Epoch, app.Clock.GetUtcNow());
		Assert.Equal(1, app.Discovery.Count);
	}

	[Fact]
	public async Task OffSchedulesNothingAndReselectsOnlyAfterAnExplicitCheck() {
		using var app = new Fixture("Off");
		using var window = app.Coordinator.Workers.OpenWindow();
		app.Coordinator.Start();
		app.Clock.Advance(TimeSpan.FromDays(1));
		window.Report(new DesktopWorkerReport(Worker, "opening", null));
		Catalog(window, 104);
		Assert.Equal(0, app.Clock.TimersCreated);
		Assert.Equal(0, app.Discovery.Count);
		Assert.Equal(DesktopUpdatePhase.Idle, app.Coordinator.Status.Phase);

		var manual = app.Coordinator.CheckAsync(CancellationToken.None);
		var request = await app.Discovery.NextAsync();
		request.Publish(106);
		var result = await manual;
		Assert.Equal(DesktopUpdatePhase.Waiting, result.Phase);
		Assert.Null(result.Selection.Build);

		app.Set(DesktopUpdateSettings.IgnoreServerVersions, true);
		app.Clock.Advance(TimeSpan.FromDays(1));
		Assert.Equal(DesktopUpdatePhase.Available, app.Coordinator.Status.Phase);
		Assert.Equal(106, app.Coordinator.Status.Selection.Build);
		Assert.Equal(DesktopUpdateMode.Off, app.Coordinator.Preferences.Mode);
		Assert.Equal(0, app.Clock.TimersCreated);
		Assert.Equal(1, app.Discovery.Count);
	}

	[Fact]
	public async Task OffCancelsAutomaticDiscoveryAndDiscardsItsLateResult() {
		using var app = new Fixture("Ask");
		app.Coordinator.Start();
		var automatic = await app.Discovery.NextAsync();

		app.Set(DesktopUpdateSettings.Mode, "Off");
		Assert.True(automatic.Cancellation.IsCancellationRequested);
		app.Clock.Advance(TimeSpan.FromHours(2));
		Assert.Equal(DesktopUpdatePhase.Idle, app.Coordinator.Status.Phase);
		Assert.False(app.Coordinator.Status.IsChecking);

		var manual = app.Coordinator.CheckAsync(CancellationToken.None);
		Assert.Equal(1, app.Discovery.Count);
		automatic.Publish(110);
		var request = await app.Discovery.NextAsync();
		Assert.Null(app.Coordinator.Status.Selection.Build);
		request.Publish(106);
		Assert.Equal(106, (await manual).Selection.Build);
		Assert.Equal(2, app.Discovery.Count);
	}

	[Fact]
	public async Task TurningOffClearsAnAutomaticOfferAndReenablingStartsAFreshCheck() {
		using var app = new Fixture("Ask");
		app.Coordinator.Start();
		var initial = await app.Discovery.NextAsync();
		initial.Publish(106);
		await Wait.UntilAsync(() => app.Coordinator.Status.Selection.Build == 106);

		app.Set(DesktopUpdateSettings.Mode, "Off");
		app.Clock.Advance(TimeSpan.FromDays(1));
		Assert.Equal(DesktopUpdatePhase.Idle, app.Coordinator.Status.Phase);
		Assert.Null(app.Coordinator.Status.Selection.Build);
		Assert.Equal(1, app.Discovery.Count);

		app.Set(DesktopUpdateSettings.Mode, "Always");
		var reenabled = await app.Discovery.NextAsync();
		reenabled.Publish(108);
		await Wait.UntilAsync(() => app.Coordinator.Status.Selection.Build == 108);
		Assert.Equal(2, app.Discovery.Count);
	}

	[Fact]
	public async Task ChannelSwitchSupersedesEvenAManualRequestAndDropsItsLateResult() {
		using var app = new Fixture("Ask");
		app.Coordinator.Start();
		var stable = await app.Discovery.NextAsync();
		var manual = app.Coordinator.CheckAsync(CancellationToken.None);

		app.Set(DesktopUpdateSettings.Channel, "Latest");
		Assert.True(stable.Cancellation.IsCancellationRequested);
		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => manual);
		Assert.Equal(DesktopUpdateChannel.Latest, app.Coordinator.Status.Channel);
		Assert.Null(app.Coordinator.Status.Selection.Build);
		Assert.Equal(1, app.Discovery.Count);
		stable.Publish(111);

		var latest = await app.Discovery.NextAsync();
		Assert.Equal(DesktopUpdateChannel.Latest, latest.Channel);
		Assert.Null(app.Coordinator.Status.Selection.Build);
		latest.Publish(112);
		await Wait.UntilAsync(() => app.Coordinator.Status.Selection.Build == 112);
		Assert.Equal(2, app.Discovery.Count);
	}

	[Fact]
	public async Task FailedManualCheckGivesAReasonAndAnOfficialLinkAndCanBeRetried() {
		using var app = new Fixture("Off");
		app.Coordinator.Start();
		var check = app.Coordinator.CheckAsync(CancellationToken.None);
		var request = await app.Discovery.NextAsync();
		request.Reply.SetException(new InvalidDataException("The manifest proof is missing."));
		var failure = await check;
		Assert.Equal(DesktopUpdatePhase.Failed, failure.Phase);
		Assert.Contains("proof is missing", failure.Detail, StringComparison.Ordinal);
		Assert.Equal("https://github.com/Kapps/weavie/releases", failure.ManualReleaseUrl);

		var retry = app.Coordinator.CheckAsync(CancellationToken.None);
		var next = await app.Discovery.NextAsync();
		next.Publish(104);
		Assert.Equal(DesktopUpdatePhase.UpToDate, (await retry).Phase);
		Assert.Null(app.Coordinator.Status.ManualReleaseUrl);
	}

	[Fact]
	public async Task DisposingTheProcessCancelsDiscoveryWithoutWaitingForItsResponse() {
		using var app = new Fixture("Always");
		app.Coordinator.Start();
		var request = await app.Discovery.NextAsync();
		var manual = app.Coordinator.CheckAsync(CancellationToken.None);

		await Task.Run(app.Coordinator.Dispose).WaitAsync(TimeSpan.FromSeconds(5));
		Assert.True(request.Cancellation.IsCancellationRequested);
		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => manual);
		request.Publish(110);
	}

	private static void Catalog(DesktopWorkerObservations.Window window, int build) =>
		window.Report(new DesktopWorkerReport(Worker, "catalog", new DesktopWorkerCatalog($"worker-{build}", $"1.2.3.{build}", true)));

	private sealed class Fixture : IDisposable {
		private readonly TempDirectory _temp = new("desktop-update-scheduling");
		private readonly SettingsStore _settings;

		internal Fixture(string mode) {
			var registry = CoreSettings.CreateRegistry();
			DesktopUpdateSettings.Register(registry, Installed);
			_settings = CoreSettings.CreateStore(registry, _temp.Combine("settings.toml"), enableWatcher: false);
			Set(DesktopUpdateSettings.Mode, mode);
			Discovery = new ControlledDiscovery(Clock);
			Coordinator = new DesktopUpdateCoordinator(Installed, _settings, Clock, Discovery);
		}

		internal DesktopUpdateCoordinator Coordinator { get; }
		internal TrackingClock Clock { get; } = new();
		internal ControlledDiscovery Discovery { get; }

		internal void Set<T>(string key, T value) => _settings.Set(key, JsonSerializer.SerializeToElement(value));

		public void Dispose() {
			Coordinator.Dispose();
			_settings.Dispose();
			_temp.Dispose();
		}
	}

	private sealed class TrackingClock : TimeProvider {
		private readonly ManualTimeProvider _clock = new();
		internal int TimersCreated { get; private set; }
		internal void Advance(TimeSpan duration) => _clock.Advance(duration);
		public override DateTimeOffset GetUtcNow() => _clock.GetUtcNow();
		public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) {
			TimersCreated++;
			return _clock.CreateTimer(callback, state, dueTime, period);
		}
	}

	private sealed class ControlledDiscovery(TimeProvider clock) : IDesktopReleaseSource {
		private readonly Channel<Request> _requests = System.Threading.Channels.Channel.CreateUnbounded<Request>();
		private int _count;
		internal int Count => Volatile.Read(ref _count);

		public Task<DesktopReleaseCatalog> ReadAsync(DesktopUpdateChannel channel, string platform, CancellationToken cancellationToken) {
			cancellationToken.ThrowIfCancellationRequested();
			var request = new Request(channel, platform, clock.GetUtcNow(), cancellationToken);
			Interlocked.Increment(ref _count);
			_requests.Writer.TryWrite(request);
			return request.Reply.Task;
		}

		public Task<DesktopDownloadedArchive> DownloadAsync(DesktopReleaseCatalog catalog, int build, CancellationToken cancellationToken) {
			cancellationToken.ThrowIfCancellationRequested();
			return Task.FromResult(new DesktopDownloadedArchive(catalog.Head with { Identity = catalog.Head.Identity with { Build = build } }, "fixture.archive"));
		}

		internal Task<Request> NextAsync() => _requests.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
		public void Dispose() => _requests.Writer.TryComplete();
	}

	private sealed record Request(DesktopUpdateChannel Channel, string Platform, DateTimeOffset At, CancellationToken Cancellation) {
		internal TaskCompletionSource<DesktopReleaseCatalog> Reply { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

		internal void Publish(int build) => Publish(build, []);

		internal void Publish(int build, DesktopHistoryEntry[] history) {
			var identity = Installed with { Channel = Channel == DesktopUpdateChannel.Stable ? "stable" : "latest", Build = build, Version = "1.2.5" };
			var candidate = new DesktopReleaseCandidate(1, identity, new DesktopReleaseArchive(2, "weavie-linux-x64.tar.gz", 1, new string('a', 64)),
				new DesktopReleaseEvidence(ReadOnlyMemory<byte>.Empty, ReadOnlyMemory<byte>.Empty, (_, _, _) => Task.CompletedTask));
			Reply.SetResult(new DesktopReleaseCatalog(Channel, candidate, [.. history]));
		}
	}
}
