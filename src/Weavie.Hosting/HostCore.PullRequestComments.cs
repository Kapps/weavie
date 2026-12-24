using Weavie.Core.Commands;
using Weavie.Core.Review;
using Weavie.Hosting.Messaging;

namespace Weavie.Hosting;

// A session's live PR review comments on the `pullRequests` feature. Core speaks repo-relative paths; the wire
// speaks absolute worktree paths, converted only here.
public sealed partial class HostCore {
	private void HandlePullRequestComments(HostSession session, MessageFeatureChannel pullRequests) {
		var comments = session.PullRequestComments;
		// A write can change more than it reports: a submitted review joins the overview, and a failed one may have
		// half-landed (a review created before its reply failed).
		async Task<CommandWireResult> Write(Task<CommandResult> write) {
			var result = await write.ConfigureAwait(false);
			session.PullRequestStatus.RequestReload();
			return CommandWireResult.From(result);
		}

		pullRequests.Handle(
			"comment", MessageActivity.ActionFailed("Posting a pull request comment"), WireJson.Default.PullRequestCommentRequest, WireJson.Default.CommandWireResult,
			(message, ct) => WorktreeRelativePath(session, message.Path) is { } path
				? Write(comments.CommentAsync(message.Number, message.HeadSha, path, message.Line, message.Body, message.Mode, ct))
				: Task.FromResult(CommandWireResult.From(CommandResult.Failure(NotInWorktree(session, message.Path)))));
		pullRequests.Handle(
			"reply", MessageActivity.ActionFailed("Posting a pull request reply"), WireJson.Default.PullRequestReplyRequest, WireJson.Default.CommandWireResult,
			(message, ct) => Write(comments.ReplyAsync(message.Number, message.ThreadId, message.Body, message.Mode, ct)));
		pullRequests.Handle(
			"editComment", MessageActivity.ActionFailed("Editing a pull request comment"), WireJson.Default.PullRequestEditRequest, WireJson.Default.CommandWireResult,
			(message, ct) => Write(comments.EditAsync(message.Number, message.Id, message.Body, ct)));
		pullRequests.Handle(
			"discardComment", MessageActivity.ActionFailed("Discarding a pending comment"), WireJson.Default.PullRequestCommentIdRequest, WireJson.Default.CommandWireResult,
			(message, ct) => Write(comments.DiscardCommentAsync(message.Number, message.Id, ct)));
		pullRequests.Handle(
			"submitReview", MessageActivity.ActionFailed("Submitting a pull request review"), WireJson.Default.PullRequestSubmitRequest, WireJson.Default.CommandWireResult,
			(message, ct) => Write(comments.SubmitReviewAsync(message.Number, message.HeadSha, message.Verdict, message.Body, ct)));
		pullRequests.Handle(
			"discardReview", MessageActivity.ActionFailed("Discarding a pending review"), WireJson.Default.PullRequestNumberRequest, WireJson.Default.CommandWireResult,
			(message, ct) => Write(comments.DiscardReviewAsync(message.Number, ct)));
		// The web asks while the user can see the PR; its comments and checks aren't tied to the agent's activity.
		// Only the request crosses the bus: a load waits on the network, which must never count against the session.
		pullRequests.Handle("refresh", MessageActivity.Droppable("Refreshing the pull request"), WireJson.Default.EmptyPayload, (_, _) => {
			session.PullRequestStatus.RequestRefresh();
			session.PullRequestStatus.RequestReload();
			return Task.CompletedTask;
		});
		pullRequests.Handle(
			"pull", MessageActivity.ActionFailed("Pulling a pull request"), WireJson.Default.PullRequestPullRequest, WireJson.Default.CommandWireResult,
			async (message, ct) => CommandWireResult.From(await PullPullRequestAsync(session, message.Head, ct).ConfigureAwait(false)));
		pullRequests.Handle(
			"issueComment", MessageActivity.ActionFailed("Commenting on the pull request"), WireJson.Default.PullRequestIssueCommentRequest, WireJson.Default.CommandWireResult,
			async (message, ct) => CommandWireResult.From(
				await session.PullRequestOverview.CommentAsync(message.Number, message.Body, ct).ConfigureAwait(false)));
		pullRequests.HandleConcurrent(
			"attachmentKind", MessageActivity.Droppable("Checking a GitHub attachment"), WireJson.Default.AttachmentKindRequest, WireJson.Default.AttachmentKindResult,
			async (message, ct) => new AttachmentKindResult(await _pullRequestDiscussion.AttachmentKindAsync(new Uri(message.Url), ct).ConfigureAwait(false)));
		pullRequests.HandleConcurrent(
			"sources", MessageActivity.ActionFailed("Loading pull request sources"), WireJson.Default.PullRequestSourcesRequest, WireJson.Default.PullRequestSources,
			(message, ct) => comments.SourcesAsync(
				WorktreeRelativePath(session, message.Path) ?? throw new InvalidOperationException(NotInWorktree(session, message.Path)),
				message.HeadSha,
				ct));
	}

	private static void PublishPullRequestComments(HostSession session, PullRequestCommentsSnapshot snapshot, MessageTarget target) =>
		target.Feature("pullRequests").Publish("comments", WireJson.Default.PullRequestCommentsWire, new(
			snapshot.Set is not { } set ? null : new PullRequestCommentSetWire(
				set.Number,
				set.Url,
				set.HeadSha,
				set.Review.Viewer,
				set.Review.ViewerIsAuthor,
				set.Review.Pending,
				[.. set.ChangedPaths.Select(path => AbsolutePath(session, path))],
				[.. set.Review.Threads.Select(thread => thread with { Path = AbsolutePath(session, thread.Path) })]),
			snapshot.Error));

	private static void PublishPullRequestOverview(PullRequestOverviewSnapshot snapshot, MessageTarget target) =>
		target.Feature("pullRequests").Publish("overview", WireJson.Default.PullRequestOverviewSnapshot, snapshot);

	private static string AbsolutePath(HostSession session, string relative) =>
		Path.GetFullPath(Path.Combine(session.WorkspaceRoot, relative));

	internal sealed record PullRequestCommentRequest(int Number, string HeadSha, string Path, int Line, string Body, CommentMode Mode);

	internal sealed record PullRequestReplyRequest(int Number, string ThreadId, string Body, CommentMode Mode);

	internal sealed record PullRequestEditRequest(int Number, string Id, string Body);

	internal sealed record PullRequestCommentIdRequest(int Number, string Id);

	internal sealed record PullRequestSubmitRequest(int Number, string HeadSha, ReviewVerdict Verdict, string Body);

	internal sealed record PullRequestNumberRequest(int Number);

	/// <summary>Pull the pull request head the user was shown.</summary>
	internal sealed record PullRequestPullRequest(string Head);

	internal sealed record PullRequestIssueCommentRequest(int Number, string Body);

	internal sealed record AttachmentKindRequest(string Url);

	internal sealed record AttachmentKindResult(AttachmentKind Kind);

	internal sealed record PullRequestSourcesRequest(string Path, string HeadSha);
}

internal sealed record PullRequestCommentsWire(PullRequestCommentSetWire? Set, string? Error);

internal sealed record PullRequestCommentSetWire(
	int Number,
	string Url,
	string HeadSha,
	ForgeUser Viewer,
	bool ViewerIsAuthor,
	PendingReview? Pending,
	IReadOnlyList<string> ChangedPaths,
	IReadOnlyList<ReviewThread> Threads);
