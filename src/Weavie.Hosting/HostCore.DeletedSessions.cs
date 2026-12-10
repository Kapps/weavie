using Weavie.Core.FileSystem;
using Weavie.Core.Sessions;

namespace Weavie.Hosting;

// Every deleted session is recorded with who deleted it and why, so "what happened to it" has an answer.
public sealed partial class HostCore {
	private sealed record SessionDeletion(DeletedBy By, string? BySession, string? Reason);

	private sealed record DeletePlan(string Label, bool Force, bool Branchless, SessionDeletion Deletion);

	// " It was deleted …" for the latest deletion of a session with this id, or nothing.
	private string DeletionOf(string sessionId) => _deletedSessions.Latest(sessionId) is not { } deleted ? "" :
		$" It was deleted {deleted.DeletedAt:u} by {(deleted.By switch { DeletedBy.User => "the user", DeletedBy.Agent => $"the agent of '{deleted.BySession}'", _ => "Weavie" })}"
		+ $"{(deleted.Reason is { } why ? $": {why}" : "")}{(deleted.Branch is { } branch ? $"; its branch '{branch}' was kept" : "")}"
		+ $"{(deleted.ConversationId is { } conversation ? $"; its {deleted.ProviderId} conversation was {conversation}" : "")}.";

	// Known only while the session is loaded, where its pull request is watched.
	private static int? OpenPullRequest(SessionSlot slot) =>
		slot.Session?.PullRequestStatus.Latest?.PullRequest is { State: PullRequestStatusInfo.Open } open ? open.Number : null;

	// The provider keeps a conversation by folder, which a branch's worktree reuses, so only its provider can reopen it.
	private DeletedSession? Resumable(SessionStart start, string branch) => _deletedSessions.All().FirstOrDefault(deleted =>
		PathIdentity.Equals(deleted.Repo, start.Repo.Root) && deleted.Branch == branch) is { ConversationId: not null } deleted
		&& deleted.ProviderId == start.AgentProviderId ? deleted : null;

	// Read before the session unloads: its pull request is known only while it is loaded.
	private async Task<DeletedSession> DeletedRecordAsync(SessionSlot slot, SessionDeletion deletion) {
		var pullRequest = slot.Session?.PullRequestStatus.Latest?.PullRequest;
		return new DeletedSession {
			Id = slot.Id,
			Label = NameOf(slot),
			Repo = slot.Repo.Root,
			Worktree = slot.WorktreePath,
			Branch = IsLiveWorktree(slot.WorktreePath) ? await CurrentBranchAsync(slot.WorktreePath, CancellationToken.None).ConfigureAwait(false) : null,
			ProviderId = slot.AgentProviderId,
			ConversationId = _agentProviders.Providers.FirstOrDefault(provider => provider.Info.Id == slot.AgentProviderId)?.ConversationId(slot.WorktreePath),
			PullRequest = pullRequest?.Url,
			PullRequestState = pullRequest?.State,
			DeletedAt = _time.GetUtcNow(),
			By = deletion.By,
			BySession = deletion.BySession,
			Reason = deletion.Reason,
		};
	}
}
