using Weavie.Core.Git;
using Xunit;

namespace Weavie.Core.Tests;

/// <summary>
/// Proves how a pull request branch is brought to its pull request's head: what counts as behind, force-pushed and
/// this branch's own, and that git never drops uncommitted work on the way.
/// </summary>
public sealed class GitSyncIntegrationTests : IDisposable {
	private const string Branch = "feature";
	private readonly TempGitRepo _repo = new("weavie-git-sync");
	private readonly GitService _git = new();
	private readonly string _base;

	public GitSyncIntegrationTests() {
		_repo.Write("a.txt", "one\n");
		_repo.Commit("initial");
		_repo.Git("switch", "--quiet", "-c", Branch);
		_base = Commit("a.txt", "one\ntwo\n");
	}

	[Fact]
	public async Task AnEqualBranch_HasNothingToPull() =>
		Assert.Equal(new PullRequestStanding(0, 0, false), await CompareAsync(_base));

	[Fact]
	public async Task ABranchThePullRequestMovedPast_IsBehindByItsCommits() {
		string head = Advance(() => {
			Commit("b.txt", "b\n");
			Commit("c.txt", "c\n");
		});

		var standing = await CompareAsync(head);

		Assert.Equal(new PullRequestStanding(2, 0, false), standing);
		Assert.True(standing.CanPull);
	}

	[Fact]
	public async Task AMergeOnThePullRequest_CountsOnce() {
		string head = Advance(() => {
			_repo.Git("switch", "--quiet", "main");
			for (int i = 0; i < 3; i++) Commit($"main{i}.txt", "main\n");
			_repo.Git("switch", "--quiet", Branch);
			_repo.Git("merge", "--quiet", "--no-edit", "main");
		});

		Assert.Equal(new PullRequestStanding(1, 0, false), await CompareAsync(head));
	}

	[Fact]
	public async Task CommitsMadeHere_AreItsOwnAndBlockAPull() {
		string head = Advance(() => Commit("b.txt", "b\n"));
		Commit("mine.txt", "mine\n");

		var standing = await CompareAsync(head);

		Assert.Equal(new PullRequestStanding(1, 1, false), standing);
		Assert.False(standing.CanPull);
		Assert.False((await CompareAsync(_base)).OutOfDate); // nothing new on the pull request
	}

	[Fact]
	public async Task AForcePush_IsToldApartFromCommitsMadeHereOnceTheHeadWasRecorded() {
		string rewritten = Advance(Rewrite);

		Assert.False((await CompareAsync(rewritten)).CanPull); // unknown: these could be this branch's own commits

		await _git.RecordPullRequestHeadAsync(_repo.Path, Branch, _base);
		Assert.Equal(new PullRequestStanding(1, 0, true), await CompareAsync(rewritten));
		Assert.True((await CompareAsync(rewritten)).CanPull);

		Commit("mine.txt", "mine\n");
		Assert.Equal(new PullRequestStanding(1, 1, true), await CompareAsync(rewritten));
	}

	[Fact]
	public async Task AForcePushThatOnlyDroppedCommits_CanBePulled() {
		string dropped = _repo.Git("rev-parse", "main").Trim();
		await _git.RecordPullRequestHeadAsync(_repo.Path, Branch, _base);

		var standing = await CompareAsync(dropped);

		Assert.Equal(new PullRequestStanding(0, 0, true), standing);
		Assert.True(standing.CanPull);
	}

	[Fact]
	public async Task RewritingTheBranchHere_IsNotBehindItsPullRequest() {
		await _git.RecordPullRequestHeadAsync(_repo.Path, Branch, _base);
		Rewrite();

		Assert.False((await CompareAsync(_base)).OutOfDate);
	}

	[Fact]
	public async Task ACheckout_IsItsBranchAndCommit_AndHasNoBranchWhenDetached() {
		Assert.Equal(new GitCheckout(Branch, _base), await _git.ReadCheckoutAsync(_repo.Path));
		_repo.Git("switch", "--quiet", "--detach");
		Assert.Equal(new GitCheckout(null, _base), await _git.ReadCheckoutAsync(_repo.Path));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task Moving_KeepsUnrelatedEditsAndRefusesToOverwriteOnes(bool forcePushed) {
		string head = Advance(() => {
			if (forcePushed) Rewrite();
			Commit("a.txt", "one\nchanged there\n");
			Commit("new.txt", "theirs\n");
		});

		_repo.Write("a.txt", "one\nedited here\n");
		var edited = await Assert.ThrowsAsync<GitException>(() => _git.MoveCheckoutAsync(_repo.Path, head, forcePushed));
		Assert.Equal("it changes files with uncommitted edits: a.txt. Commit or stash them first.", edited.Message);

		_repo.Git("add", "a.txt");
		await Assert.ThrowsAsync<GitException>(() => _git.MoveCheckoutAsync(_repo.Path, head, forcePushed));
		_repo.Git("restore", "--staged", "--worktree", "a.txt");

		_repo.Write("new.txt", "mine\n");
		var untracked = await Assert.ThrowsAsync<GitException>(() => _git.MoveCheckoutAsync(_repo.Path, head, forcePushed));
		Assert.Contains("new.txt", untracked.Message, StringComparison.Ordinal);
		Assert.Equal("mine\n", File.ReadAllText(Path.Combine(_repo.Path, "new.txt")));
		File.Delete(Path.Combine(_repo.Path, "new.txt"));
		Assert.Equal(_base, _repo.Head());

		_repo.Write("scratch.txt", "scratch\n");
		await _git.MoveCheckoutAsync(_repo.Path, head, forcePushed);
		Assert.Equal(head, _repo.Head());
		Assert.Equal("scratch\n", File.ReadAllText(Path.Combine(_repo.Path, "scratch.txt")));
	}

	[Fact]
	public async Task MovingAnUnheldBranch_RefusesOneAWorktreeHolds() {
		string head = Advance(() => Commit("b.txt", "b\n"));

		await Assert.ThrowsAsync<GitException>(() => _git.MoveBranchAsync(_repo.Path, Branch, head));

		_repo.Git("switch", "--quiet", "main");
		await _git.MoveBranchAsync(_repo.Path, Branch, head);
		Assert.Equal(head, _repo.Git("rev-parse", Branch).Trim());
	}

	[Fact]
	public async Task OnlyARemoteTrackingRef_NamesARemoteBranch() {
		_repo.Git("update-ref", "refs/remotes/origin/topic/one", "HEAD");
		_repo.Git("tag", "v1");

		Assert.Equal(new RemoteBranch("origin", "topic/one"), await _git.RemoteTrackingBranchAsync(_repo.Path, "origin/topic/one"));
		foreach (string other in new[] { "main", "v1", "HEAD", "HEAD^", _base, "origin/missing", "--all" }) {
			Assert.Null(await _git.RemoteTrackingBranchAsync(_repo.Path, other));
		}
	}

	[Fact]
	public async Task SessionsRecordingTheirBranchesAtOnce_AllSucceed() {
		await Task.WhenAll(Enumerable.Range(0, 12).Select(i =>
			new GitService().RecordPullRequestHeadAsync(_repo.Path, $"branch-{i}", _base)));

		Assert.Equal(12, _repo.Git("config", "--get-regexp", "weavie-pr-head").Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
	}

	private Task<PullRequestStanding> CompareAsync(string head) => _git.CompareWithPullRequestAsync(_repo.Path, Branch, _repo.Head(), head);

	// What the pull request becomes when its author does this elsewhere: the local branch stays where it was.
	private string Advance(Action author) {
		author();
		string head = _repo.Head();
		_repo.Git("reset", "--quiet", "--hard", _base);
		return head;
	}

	private void Rewrite() => _repo.Git("commit", "--quiet", "--amend", "-m", "rewritten");

	private string Commit(string path, string content) {
		_repo.Write(path, content);
		return _repo.Commit(path);
	}

	public void Dispose() => _repo.Dispose();
}
