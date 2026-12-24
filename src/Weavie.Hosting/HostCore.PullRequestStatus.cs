using Weavie.Core.Git;
using Weavie.Core.Review;
using Weavie.Core.Sessions;
using Weavie.Hosting.Messaging;

namespace Weavie.Hosting;

public sealed partial class HostCore {
	private static readonly PullRequestPollIntervals PullRequestPolling = new(TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(5));

	private void AttachPullRequestStatus(HostSession session) {
		session.AttachPullRequestSync(CreatePullRequestSync(session));
		var comments = new PullRequestComments(
			session.WorkspaceRoot,
			_reviewComments,
			snapshot => PublishPullRequestComments(session, snapshot, session.Bus.BroadcastTarget));
		var overview = new PullRequestOverview(
			_pullRequestDiscussion,
			snapshot => PublishPullRequestOverview(snapshot, session.Bus.BroadcastTarget));
		var monitor = new PullRequestStatusMonitor(
			session.Background,
			ct => ResolvePullRequestStatusAsync(session, ct),
			async (status, ct) => {
				session.Bus.BroadcastTarget.Feature("git").Publish("pullRequest", WireJson.Default.PullRequestStatusSnapshot, status);
				session.ReviewCommits.RequestRefresh();
				// The comments fetch the pull request's head, so the check of the checkout against it runs after them.
				await Task.WhenAll(comments.TrackAsync(status.Target, ct), overview.TrackAsync(status.Target, ct)).ConfigureAwait(false);
				if (session.PullRequestSync.Latest is not { Error: null } sync || status.Error is not null || sync.Head != status.Target?.HeadSha) {
					session.PullRequestSync.RefreshNow();
				}
			},
			ct => Task.WhenAll(comments.RefreshAsync(ct), overview.RefreshAsync(ct)),
			Task.Delay,
			PullRequestPolling);
		session.AttachPullRequestStatus(monitor, comments, overview);
	}

	private void PushPullRequestStatus(HostSession session) =>
		session.PullRequestStatus.RequestRefresh();

	private void PushPullRequestStatus(HostSession session, MessageTarget target) {
		if (session.PullRequestStatus.Latest is { } latest) {
			target.Feature("git").Publish("pullRequest", WireJson.Default.PullRequestStatusSnapshot, latest);
		}

		PublishPullRequestComments(session, session.PullRequestComments.Latest, target);
		PublishPullRequestOverview(session.PullRequestOverview.Latest, target);
		PushPullRequestSync(session, target);

		session.PullRequestStatus.RequestRefresh();
	}

	private async Task<PullRequestStatusSnapshot> ResolvePullRequestStatusAsync(
		HostSession session,
		CancellationToken ct) {
		string? branch = null;
		try {
			branch = await new GitService()
				.GetCurrentBranchAsync(session.WorkspaceRoot, ct)
				.ConfigureAwait(false);
			if (branch is null || await ResolveOriginRepoAsync(session, ct).ConfigureAwait(false) is not { } headRepo) {
				return new PullRequestStatusSnapshot(branch, null, null, null);
			}

			if (!headRepo.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)) {
				return Unsupported(branch, headRepo.Host);
			}

			var upstream = await ResolveRemoteRepoAsync(session.WorkspaceRoot, "upstream", ct).ConfigureAwait(false);
			var baseRepo = upstream ?? headRepo;
			string baseRemote = upstream is null ? "origin" : "upstream";
			if (!baseRepo.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)) {
				return Unsupported(branch, baseRepo.Host);
			}

			var found = await _pullRequests.FindForBranchAsync(
				baseRepo,
				headRepo.Owner,
				branch,
				ct).ConfigureAwait(false);
			if (found is null) {
				return new PullRequestStatusSnapshot(branch, null, null, null);
			}

			string url = _pullRequests.RefUrlBase(baseRepo) + found.Number;
			return new PullRequestStatusSnapshot(
				branch,
				new PullRequestStatusInfo(found.Number, url, StateName(found.State)),
				null,
				new PullRequestTarget(baseRepo, baseRemote, found.Number, found.HeadSha, found.BaseRef, found.BaseSha, url));
		} catch (OperationCanceledException) when (ct.IsCancellationRequested) {
			throw;
		} catch (Exception ex) {
			return new PullRequestStatusSnapshot(branch, null, ex.Message, null);
		}
	}

	private static PullRequestStatusSnapshot Unsupported(string branch, string host) =>
		new(branch, null, $"Automatic pull request detection doesn't support {host}.", null);

	private static string StateName(PullRequestState state) => state switch {
		PullRequestState.Open => PullRequestStatusInfo.Open,
		PullRequestState.Merged => PullRequestStatusInfo.Merged,
		PullRequestState.Closed => PullRequestStatusInfo.Closed,
		_ => throw new ArgumentOutOfRangeException(nameof(state), state, "unhandled pull request state"),
	};
}
