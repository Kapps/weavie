using System.Text.Json.Serialization;
using Weavie.Core.Commands;
using Weavie.Core.Git;
using Weavie.Hosting.Messaging;

namespace Weavie.Hosting;

// Keeps the remote branch a review compares with current: fetched when the review opens, is asked for again or is
// restored, and on command. A fetch only writes the remote-tracking ref; the review follows that ref (see
// HostCore.ReviewHead.cs). See docs/specs/review-state.md.
public sealed partial class HostCore {
	private static void AttachReviewBase(HostSession session) {
		session.Commands.RegisterHandler(CoreCommands.ReviewFetchBase, (_, ct) => FetchOpenReviewBaseAsync(session, ct));
		if (ActiveReview(session) is { } restored) StartReviewBaseFetch(session, restored.Target);
	}

	private static void StartReviewBaseFetch(HostSession session, string target) =>
		_ = session.Background.Run(ct => FetchReviewBaseAsync(session, target, ct));

	private static async Task<CommandResult> FetchOpenReviewBaseAsync(HostSession session, CancellationToken ct) {
		if (ActiveReview(session) is not { } review) {
			return CommandResult.Failure("There's no branch or pull request review open.");
		}

		return await FetchReviewBaseAsync(session, review.Target, session.Background.Stopping).WaitAsync(ct).ConfigureAwait(false);
	}

	private static async Task<CommandResult> FetchReviewBaseAsync(HostSession session, string target, CancellationToken ct) =>
		await new GitService().RemoteTrackingBranchAsync(session.WorkspaceRoot, target, ct).ConfigureAwait(false) is { } branch
			? await FetchReviewBaseAsync(session, target, branch, ct).ConfigureAwait(false)
			: CommandResult.Failure($"'{target}' isn't a remote branch, so there's nothing to fetch.");

	/// <summary>Fetches <paramref name="branch"/>, which a review names <paramref name="target"/>, publishing how it goes to the page.</summary>
	private static async Task<CommandResult> FetchReviewBaseAsync(
		HostSession session, string target, RemoteBranch branch, CancellationToken ct) {
		var fetching = new ReviewBaseSnapshot(target, ReviewBaseState.Fetching, null);
		session.ReviewBase = fetching;
		PushReviewBase(session, session.Bus.BroadcastTarget);
		string? error = null;
		try {
			await session.Repo.RemoteFetches.FetchAsync(session.Repo.Root, branch, ct).ConfigureAwait(false);
		} catch (GitException ex) {
			error = ex.Message;
		}

		if (session.FinishReviewBase(fetching, new(target, error is null ? ReviewBaseState.Fetched : ReviewBaseState.Failed, error))) {
			PushReviewBase(session, session.Bus.BroadcastTarget);
		}

		return error is null ? CommandResult.Success($"Fetched {target}.") : CommandResult.Failure($"Couldn't fetch {target}: {error}");
	}

	private static void PushReviewBase(HostSession session, MessageTarget target) {
		if (session.ReviewBase is { } latest) {
			target.Feature("review").Publish("base", WireJson.Default.ReviewBaseSnapshot, latest);
		}
	}
}

/// <summary>How the last fetch of a review's <paramref name="Target"/> went; <paramref name="Error"/> is git's reason when it failed.</summary>
internal sealed record ReviewBaseSnapshot(string Target, ReviewBaseState Fetch, string? Error);

/// <summary>Where a review base's fetch stands.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ReviewBaseState>))]
internal enum ReviewBaseState {
	[JsonStringEnumMemberName("fetching")]
	Fetching,

	[JsonStringEnumMemberName("fetched")]
	Fetched,

	[JsonStringEnumMemberName("failed")]
	Failed,
}
