using Weavie.Core.FileSystem;
using Weavie.Core.Sessions;

namespace Weavie.Hosting;

// Every deleted session is recorded with who deleted it and why, so "what happened to it" has an answer.
public sealed partial class HostCore {
	private sealed record SessionDeletion(string By, string? Reason);

	private sealed record DeletePlan(string Label, bool Force, bool Branchless, SessionDeletion Deletion);

	// " It was deleted …" for the latest deletion of a session with this id, or nothing.
	private string DeletionOf(string sessionId) => _deletedSessions.Latest(sessionId) is not { } deleted ? "" :
		$" It was deleted {deleted.DeletedAt:u} by {deleted.By}{(deleted.Reason is { } why ? $": {why}" : "")}"
		+ $"{(deleted.Branch is { } branch ? $"; its branch '{branch}' was kept" : "")}.";

	// Known only while the session is loaded, where its pull request is watched.
	private static int? OpenPullRequest(SessionSlot slot) =>
		slot.Session?.PullRequestStatus.Latest?.PullRequest is { State: PullRequestStatusInfo.Open } open ? open.Number : null;

	// The provider keeps a conversation by folder, which a branch's worktree reuses, so only its provider can reopen it.
	private DeletedSession? Resumable(SessionStart start, string branch) => _deletedSessions.All().FirstOrDefault(deleted =>
		PathIdentity.Equals(deleted.Repo, start.Repo.Root) && deleted.Branch == branch) is { ConversationId: not null } deleted
		&& deleted.ProviderId == start.AgentProviderId ? deleted : null;

	// Read before the session unloads: its pull request is known only while it is loaded.
	private async Task<DeletedSession> DeletedRecordAsync(SessionSlot slot, SessionDeletion deletion) => new(
		slot.Id,
		slot.Repo.Root,
		IsLiveWorktree(slot.WorktreePath) ? await CurrentBranchAsync(slot.WorktreePath, CancellationToken.None).ConfigureAwait(false) : null,
		slot.AgentProviderId,
		_agentProviders.Providers.FirstOrDefault(provider => provider.Info.Id == slot.AgentProviderId)?.ConversationId(slot.WorktreePath),
		slot.Session?.PullRequestStatus.Latest?.PullRequest is { } pr ? $"{pr.Url} ({pr.State})" : null,
		_time.GetUtcNow(),
		deletion.By,
		deletion.Reason);
}
