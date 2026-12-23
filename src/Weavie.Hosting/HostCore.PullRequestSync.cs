using Weavie.Core.Commands;
using Weavie.Core.Git;
using Weavie.Core.Review;
using Weavie.Hosting.Messaging;

namespace Weavie.Hosting;

// How a session's branch stands against its open pull request, and moving it to the pull request's head. Checked
// again when either side moves. See docs/specs/open-pr.md.
public sealed partial class HostCore {
	private CoalescedSnapshotMonitor<PullRequestSyncSnapshot> CreatePullRequestSync(HostSession session) =>
		new(
			session.Background,
			ct => ResolvePullRequestSyncAsync(session, ct),
			sync => session.Bus.BroadcastTarget.Feature("pullRequests").Publish("sync", WireJson.Default.PullRequestSyncSnapshot, sync));

	private static void PushPullRequestSync(HostSession session, MessageTarget target) {
		if (session.PullRequestSync.Latest is { } latest) {
			target.Feature("pullRequests").Publish("sync", WireJson.Default.PullRequestSyncSnapshot, latest);
		}
	}

	private static async Task<PullRequestSyncSnapshot> ResolvePullRequestSyncAsync(HostSession session, CancellationToken ct) {
		if (session.PullRequestStatus.Latest is not { } status) {
			return PullRequestSyncSnapshot.None;
		}

		int failures = session.PullRequestSync.Latest?.Failures ?? 0;
		if (status.PullRequest is null) {
			// Without an answer from GitHub, only an open pull request review says there is one to be unsure about.
			return status.Error is { } unknown && ActiveReview(session) is { PrNumber: > 0 }
				? PullRequestSyncSnapshot.None with { Error = unknown, Failures = failures + 1 }
				: PullRequestSyncSnapshot.None;
		}

		if (status is not { Branch: { } branch, PullRequest.State: PullRequestStatusInfo.Open, Target: { HeadSha.Length: > 0 } target }) {
			return PullRequestSyncSnapshot.None;
		}

		var git = new GitService();
		string worktree = session.WorkspaceRoot;
		try {
			// A head already compared with is here, so a move of HEAD asks nothing of the remote.
			if (session.PullRequestSync.Latest?.Head != target.HeadSha) {
				await FetchPullRequestHeadAsync(git, worktree, target.Remote, target.HeadSha, ct).ConfigureAwait(false);
			}

			string revision = await git.GetHeadCommitAsync(worktree, ct).ConfigureAwait(false);
			var standing = await git.CompareWithPullRequestAsync(worktree, branch, target.HeadSha, ct).ConfigureAwait(false);
			if (standing is { Own: 0, ForcePushed: false }) {
				await git.RecordPullRequestHeadAsync(worktree, branch, revision, ct).ConfigureAwait(false);
			}

			return new(revision, target.HeadSha, standing, status.Error, status.Error is null ? 0 : failures + 1);
		} catch (GitException ex) {
			return PullRequestSyncSnapshot.None with { Error = ex.Message, Failures = failures + 1 };
		}
	}

	private static Task FetchPullRequestHeadAsync(GitService git, string directory, string remote, string head, CancellationToken ct) =>
		GitService.WithinFetchTimeoutAsync(remote, bounded => git.FetchCommitAsync(directory, remote, head, bounded), ct);

	/// <summary>
	/// Moves the session's branch and files to <paramref name="head"/>, the pull request head the user was shown, when
	/// that loses nothing.
	/// </summary>
	private static async Task<CommandResult> PullPullRequestAsync(HostSession session, string head, CancellationToken ct) {
		if (session.PullRequestStatus.Latest is not { Branch: { } branch, Target: { } target }) {
			return CommandResult.Failure("This session's branch has no pull request to pull.");
		}

		var git = new GitService();
		try {
			await FetchPullRequestHeadAsync(git, session.WorkspaceRoot, target.Remote, head, ct).ConfigureAwait(false);
			var standing = await git.CompareWithPullRequestAsync(session.WorkspaceRoot, branch, head, ct).ConfigureAwait(false);
			if (!standing.CanPull) {
				return CommandResult.Failure(standing.OutOfDate
					? $"Couldn't pull PR #{target.Number}: {standing.Own} of this branch's commits aren't on it. Push or rebase them first."
					: $"This branch already has everything on PR #{target.Number}.");
			}

			await git.MoveCheckoutAsync(session.WorkspaceRoot, head, standing.ForcePushed, ct).ConfigureAwait(false);
			return CommandResult.Success($"Pulled PR #{target.Number}.");
		} catch (GitException ex) {
			return CommandResult.Failure($"Couldn't pull PR #{target.Number}: {ex.Message}");
		}
	}

	/// <summary>
	/// Readies <paramref name="branch"/> for a worktree at the pull request's <paramref name="head"/>: created there, or
	/// moved there when no worktree holds it and that loses nothing. Its overview says so when it stays behind.
	/// </summary>
	private static async Task PreparePullRequestBranchAsync(string root, string branch, string head, CancellationToken ct) {
		var git = new GitService();
		bool exists = await git.BranchExistsAsync(root, branch, ct).ConfigureAwait(false);
		if (exists && await WorktreeOnBranchAsync(root, branch, ct).ConfigureAwait(false) is not null) {
			return;
		}

		try {
			await FetchPullRequestHeadAsync(git, root, "origin", head, ct).ConfigureAwait(false);
		} catch (GitException) when (exists) {
			// It opens where it is; its review then reports that the pull request couldn't be checked.
			return;
		}

		if (!exists) {
			await git.CreateBranchAsync(root, branch, head, ct).ConfigureAwait(false);
		} else if ((await git.CompareWithPullRequestAsync(root, branch, head, ct).ConfigureAwait(false)).CanPull) {
			await git.MoveBranchAsync(root, branch, head, ct).ConfigureAwait(false);
		}
	}
}

/// <summary>How a session's checkout stands against its open pull request, all empty when it has none.</summary>
/// <param name="Revision">The commit checked out, which a review of the pull request shows.</param>
/// <param name="Head">The pull request's head.</param>
/// <param name="Standing">How the branch stands against that head.</param>
/// <param name="Error">Why the pull request's head couldn't be checked, or null.</param>
/// <param name="Failures">How many checks in a row have failed; each one answers whoever asked for it.</param>
internal sealed record PullRequestSyncSnapshot(string? Revision, string? Head, PullRequestStanding? Standing, string? Error, int Failures) {
	public static PullRequestSyncSnapshot None { get; } = new(null, null, null, null, 0);
}
