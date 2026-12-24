using Xunit;

namespace Weavie.Hosting.Tests;

public sealed class GitMetadataWatcherTests {
	[Fact]
	public async Task LinkedWorktreeCommitAndHeadChangeInvalidateStatus() {
		using var root = new TempDirectory("weavie-git-watch");
		string repository = root.CreateDirectory("repository");
		string worktree = root.Combine("linked");
		TempGitRepo.Init(repository);
		File.WriteAllText(Path.Combine(repository, "file.txt"), "initial\n");
		TempGitRepo.Run(repository, "add", "file.txt");
		Commit(repository, "initial");
		TempGitRepo.Run(repository, "branch", "linked");
		TempGitRepo.Run(repository, "worktree", "add", "--quiet", worktree, "linked");

		await using var background = new SessionTaskScope(_ => { });
		int invalidations = 0;
		int headMoves = 0;
		int remoteMoves = 0;
		_ = new GitMetadataWatcher(
			background,
			worktree,
			headMoved => {
				if (headMoved) Interlocked.Increment(ref headMoves);
				Interlocked.Increment(ref invalidations);
			},
			() => Interlocked.Increment(ref remoteMoves),
			() => { },
			error => throw error);

		File.WriteAllText(Path.Combine(worktree, "file.txt"), "committed\n");
		TempGitRepo.Run(worktree, "add", "file.txt");
		Commit(worktree, "linked commit");
		await Wait.UntilAsync(() => Volatile.Read(ref headMoves) > 0);
		int afterCommit = Volatile.Read(ref headMoves);

		TempGitRepo.Run(worktree, "switch", "--quiet", "--detach", "HEAD");
		await Wait.UntilAsync(() => Volatile.Read(ref headMoves) > afterCommit);

		// A fetch moves only remote branches: the review follows its base without HEAD having moved.
		Assert.Equal(0, Volatile.Read(ref remoteMoves));
		int afterSwitch = Volatile.Read(ref headMoves);
		TempGitRepo.Run(repository, "update-ref", "refs/remotes/origin/main", "HEAD");
		await Wait.UntilAsync(() => Volatile.Read(ref remoteMoves) > 0);
		Assert.Equal(afterSwitch, Volatile.Read(ref headMoves));
	}

	[Theory]
	[InlineData("refs/heads/topic/current", true)]
	[InlineData("refs/remotes/origin/main", false)]
	public async Task ARefWrittenIntoANewFolderIsSeen(string name, bool movesHead) {
		using var root = new TempDirectory("weavie-git-watch");
		TempGitRepo.Init(root.Path);
		TempGitRepo.Run(root.Path, "symbolic-ref", "HEAD", "refs/heads/topic/current");

		await using var background = new SessionTaskScope(_ => { });
		int moves = 0;
		void Moved(bool moved) {
			if (moved) Interlocked.Increment(ref moves);
		}

		_ = new GitMetadataWatcher(
			background, root.Path, moved => Moved(moved && movesHead), () => Moved(!movesHead), () => { }, error => throw error);

		// Packing refs removes their emptied folders, so the next write makes a folder and its ref together.
		string file = Path.Combine(root.Path, ".git", name);
		for (int round = 0; round < 20; round++) {
			int before = Volatile.Read(ref moves);
			Directory.CreateDirectory(Path.GetDirectoryName(file)!);
			File.WriteAllText(file, "");
			await Wait.UntilAsync(() => Volatile.Read(ref moves) > before);
			Directory.Delete(Path.GetDirectoryName(file)!, recursive: true);
		}
	}

	private static void Commit(string repository, string message) =>
		TempGitRepo.Run(repository, "commit", "--quiet", "-m", message);
}
