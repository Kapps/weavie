using Weavie.Core.FileSystem;
using Weavie.Core.Sessions;
using Xunit;

namespace Weavie.Core.Tests;

/// <summary>Exercises <see cref="DeletedSessionLog"/> over the in-memory filesystem.</summary>
public sealed class DeletedSessionLogTests {
	private const string StorePath = "/weavie-deleted-sessions-tests/deleted-sessions.json";

	[Fact]
	public void DeletionsPersistAndTheLatestOfAnIdWins() {
		var fs = new InMemoryFileSystem();
		var log = new DeletedSessionLog(fs, StorePath);
		log.Record(Deleted("a", "first"));
		log.Record(Deleted("b", "other"));
		log.Record(Deleted("a", "second"));

		var reloaded = new DeletedSessionLog(fs, StorePath);

		Assert.Equal(["second", "other", "first"], reloaded.All().Select(deleted => deleted.Reason));
		Assert.Equal("second", reloaded.Latest("a")?.Reason);
		Assert.Null(reloaded.Latest("c"));
	}

	private static DeletedSession Deleted(string id, string reason) => new() {
		Id = id,
		Label = id,
		Repo = "/repo",
		Worktree = $"/repo/wt/{id}",
		Branch = id,
		ProviderId = "claude-acp",
		ConversationId = null,
		PullRequest = null,
		PullRequestState = null,
		DeletedAt = DateTimeOffset.UnixEpoch,
		By = DeletedBy.Agent,
		BySession = "main",
		Reason = reason,
	};
}
