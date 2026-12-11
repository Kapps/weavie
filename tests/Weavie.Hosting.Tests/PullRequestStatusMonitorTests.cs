using System.Threading.Channels;
using Weavie.Core.Review;
using Weavie.Core.Sessions;
using Xunit;

namespace Weavie.Hosting.Tests;

public sealed class PullRequestStatusMonitorTests {
	[Fact]
	public async Task ActiveStatus_PollsAndLeavingActiveRunsAFinalProbe() {
		await using var background = new SessionTaskScope(_ => { });
		var delay = new ManualDelay();
		int calls = 0;
		var monitor = new PullRequestStatusMonitor(
			background,
			_ => Task.FromResult(Snapshot(Interlocked.Increment(ref calls))),
			(_, _) => Task.CompletedTask,
			_ => Task.CompletedTask,
			delay.WaitAsync,
			Intervals);

		monitor.UpdateStatus(SessionStatus.Working);
		await Wait.UntilAsync(() => calls == 1);
		var firstPoll = await delay.NextAsync();
		Assert.Equal(TimeSpan.FromSeconds(30), firstPoll.Duration);

		firstPoll.Elapsed.TrySetResult();
		await Wait.UntilAsync(() => calls == 2);
		await delay.NextAsync();
		monitor.UpdateStatus(SessionStatus.NeedsInput);

		await Wait.UntilAsync(() => calls == 3);
	}

	[Fact]
	public async Task WatchingOnAScript_PollsAtTheQuietRate() {
		await using var background = new SessionTaskScope(_ => { });
		var delay = new ManualDelay();
		int calls = 0;
		var monitor = new PullRequestStatusMonitor(
			background,
			_ => Task.FromResult(Snapshot(Interlocked.Increment(ref calls))),
			(_, _) => Task.CompletedTask,
			_ => Task.CompletedTask,
			delay.WaitAsync,
			Intervals);

		monitor.UpdateStatus(SessionStatus.Working);
		await Wait.UntilAsync(() => calls == 1);
		await delay.NextAsync();
		monitor.UpdateStatus(SessionStatus.Watching);

		await Wait.UntilAsync(() => calls == 2);
		Assert.Equal(TimeSpan.FromMinutes(5), (await delay.NextAsync()).Duration);
	}

	[Fact]
	public async Task QuietSession_PollsSlowlyWhileItsPullRequestIsOpenAndPublishesOnlyChanges() {
		await using var background = new SessionTaskScope(_ => { });
		var delay = new ManualDelay();
		var states = new Queue<string>([PullRequestStatusInfo.Open, PullRequestStatusInfo.Open, PullRequestStatusInfo.Merged]);
		var published = new List<string>();
		var reloaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var monitor = new PullRequestStatusMonitor(
			background,
			_ => Task.FromResult(new PullRequestStatusSnapshot(
				"feature", new PullRequestStatusInfo(7, "https://example.test/pull/7", states.Dequeue()), null, null)),
			(snapshot, _) => {
				lock (published) {
					published.Add(snapshot.PullRequest!.State);
				}

				return Task.CompletedTask;
			},
			_ => {
				reloaded.TrySetResult();
				return Task.CompletedTask;
			},
			delay.WaitAsync,
			Intervals);

		monitor.RequestRefresh();
		var firstPoll = await delay.NextAsync();
		Assert.Equal(Intervals.QuietOpen, firstPoll.Duration);
		firstPoll.Elapsed.TrySetResult();
		(await delay.NextAsync()).Elapsed.TrySetResult();
		await Wait.UntilAsync(() => monitor.Latest?.PullRequest?.State == PullRequestStatusInfo.Merged);

		// The reload is read after the monitor has chosen whether to keep polling a merged pull request.
		monitor.RequestReload();
		await reloaded.Task;
		Assert.False(delay.HasPending);
		lock (published) {
			Assert.Equal([PullRequestStatusInfo.Open, PullRequestStatusInfo.Merged], published);
		}
	}

	[Fact]
	public async Task RefreshesDuringAProbe_CoalesceIntoOnePendingProbe() {
		await using var background = new SessionTaskScope(_ => { });
		var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		int calls = 0;
		var monitor = new PullRequestStatusMonitor(
			background,
			async ct => {
				if (Interlocked.Increment(ref calls) == 1) {
					firstStarted.TrySetResult();
					await releaseFirst.Task.WaitAsync(ct);
				}

				return Snapshot(calls);
			},
			(_, _) => Task.CompletedTask,
			_ => Task.CompletedTask,
			Task.Delay,
			Intervals);

		monitor.RequestRefresh();
		await firstStarted.Task;
		monitor.RequestRefresh();
		monitor.RequestRefresh();
		Assert.Equal(1, calls);

		releaseFirst.TrySetResult();
		await Wait.UntilAsync(() => calls == 2);
		Assert.Equal(2, calls);
	}

	[Fact]
	public async Task ReloadsDuringAStalledReload_CoalesceWithoutProbing() {
		await using var background = new SessionTaskScope(_ => { });
		var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		int reloads = 0;
		int probes = 0;
		var monitor = new PullRequestStatusMonitor(
			background,
			_ => Task.FromResult(Snapshot(Interlocked.Increment(ref probes))),
			(_, _) => Task.CompletedTask,
			async ct => {
				if (Interlocked.Increment(ref reloads) == 1) {
					firstStarted.TrySetResult();
					await releaseFirst.Task.WaitAsync(ct);
				}
			},
			Task.Delay,
			Intervals);

		monitor.RequestReload();
		await firstStarted.Task;
		monitor.RequestReload();
		monitor.RequestReload();
		Assert.Equal(1, reloads);

		releaseFirst.TrySetResult();
		await Wait.UntilAsync(() => reloads == 2);
		Assert.Equal(0, probes);

		// Signals drain in order, so this probe proves no third reload was left queued.
		monitor.RequestRefresh();
		await Wait.UntilAsync(() => probes == 1);
		Assert.Equal(2, reloads);
	}

	[Fact]
	public async Task TransientFailure_PreservesTheLastGoodPullRequestForTheSameBranch() {
		await using var background = new SessionTaskScope(_ => { });
		var snapshots = new Queue<PullRequestStatusSnapshot>([
			new PullRequestStatusSnapshot(
				"feature",
				new PullRequestStatusInfo(123, "https://example.test/pull/123", "open"),
				null,
				Target),
			new PullRequestStatusSnapshot("feature", null, "network unavailable", null),
		]);
		var published = new List<PullRequestStatusSnapshot>();
		var monitor = new PullRequestStatusMonitor(
			background,
			_ => Task.FromResult(snapshots.Dequeue()),
			(snapshot, _) => {
				published.Add(snapshot);
				return Task.CompletedTask;
			},
			_ => Task.CompletedTask,
			Task.Delay,
			Intervals);

		monitor.RequestRefresh();
		await Wait.UntilAsync(() => published.Count == 1);
		monitor.RequestRefresh();
		await Wait.UntilAsync(() => published.Count == 2);

		Assert.Equal(123, published[1].PullRequest?.Number);
		Assert.Equal("network unavailable", published[1].Error);
		Assert.Equal(Target, published[1].Target);
	}

	private static readonly PullRequestPollIntervals Intervals = new(TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(5));

	private static readonly PullRequestTarget Target = new(
		new RepoRef("github.com", "Kapps", "weavie"), "origin", 123, new string('a', 40), "main", new string('b', 40), "https://example.test/pull/123");

	private static PullRequestStatusSnapshot Snapshot(int number) =>
		new(
			"feature",
			new PullRequestStatusInfo(number, $"https://example.test/pull/{number}", "open"),
			null,
			null);

	private sealed class ManualDelay {
		private readonly Channel<DelayCall> _calls = Channel.CreateUnbounded<DelayCall>();

		public async Task WaitAsync(TimeSpan duration, CancellationToken ct) {
			var elapsed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
			using var registration = ct.Register(() => elapsed.TrySetCanceled(ct));
			await _calls.Writer.WriteAsync(new DelayCall(duration, elapsed), ct);
			await elapsed.Task;
		}

		public ValueTask<DelayCall> NextAsync() => _calls.Reader.ReadAsync();

		public bool HasPending => _calls.Reader.TryPeek(out _);
	}

	private sealed record DelayCall(TimeSpan Duration, TaskCompletionSource Elapsed);
}
