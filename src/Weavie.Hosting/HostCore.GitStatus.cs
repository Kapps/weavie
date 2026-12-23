using Weavie.Core.Git;
using Weavie.Hosting.Messaging;

namespace Weavie.Hosting;

// Publishes each session's Git-owned branch, dirty state, and diff-against-HEAD line totals.
public sealed partial class HostCore {
	private void AttachGitStatus(HostSession session) {
		var monitor = new CoalescedSnapshotMonitor<GitStatusSnapshot>(
			session.Background,
			ct => ResolveGitStatusAsync(session, ct),
			status => session.Bus.BroadcastTarget.Feature("git").Publish("status", WireJson.Default.GitStatusSnapshot, status));
		session.AttachGitStatus(monitor);
		var commits = AttachReviewCommits(session);
		var reviewHead = AttachReviewHead(session);
		_ = new GitMetadataWatcher(
			session.Background,
			session.WorkspaceRoot,
			headMoved => {
				if (headMoved) session.ReviewListing.HeadMoved();
				monitor.RequestRefresh();
				commits.RequestRefresh();
				reviewHead.RefreshNow();
				if (headMoved) session.PullRequestSync.RefreshNow();
			},
			// A fetch moved a remote branch, which may be what the review compares with; HEAD is where it was.
			() => {
				commits.RequestRefresh();
				reviewHead.RequestRefresh();
			},
			// Another process's read releases the index lock with no change, so only a review waiting on it looks again.
			() => {
				if (reviewHead.Latest == ReviewHeadSnapshot.Waiting) reviewHead.RefreshNow();
			},
			error => PostForSession(session, () => {
				if (!session.EndIfWorkspaceRootIsGone(error.Message)) {
					Notify(session, "warn", error.Message);
				}
			}));
		monitor.RequestRefresh();
	}

	private void PushGitStatus(HostSession session) =>
		session.GitStatus.RequestRefresh();

	private void PushGitStatus(HostSession session, Messaging.MessageTarget target) {
		if (session.GitStatus.Latest is { } latest) {
			target.Feature("git").Publish("status", WireJson.Default.GitStatusSnapshot, latest);
		}

		session.GitStatus.RequestRefresh();
	}

	private static async Task<GitStatusSnapshot> ResolveGitStatusAsync(
		HostSession session,
		CancellationToken ct) {
		var git = new GitService();
		GitStatusSummary status;
		try {
			status = await git.GetStatusSummaryAsync(session.WorkspaceRoot, ct).ConfigureAwait(false);
		} catch (GitException) {
			return new GitStatusSnapshot(null, false, null, null, null);
		}

		try {
			var counts = await git.GetHeadDiffLineCountsAsync(session.WorkspaceRoot, ct).ConfigureAwait(false);
			return new GitStatusSnapshot(status.Branch, status.Dirty, counts.Added, counts.Removed, null);
		} catch (GitException ex) {
			return new GitStatusSnapshot(status.Branch, status.Dirty, null, null, ex.Message);
		}
	}
}

internal sealed record GitStatusSnapshot(
	string? Branch,
	bool Dirty,
	int? Added,
	int? Removed,
	string? Error);
