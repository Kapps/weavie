using System.Text.Json;
using Weavie.Core.Commands;
using Xunit;

namespace Weavie.Hosting.Tests;

/// <summary>
/// An open review belongs to the branch it was opened on: checking out another branch closes it, and merging its
/// target in moves its merge-base so the target's merged work never shows as the branch's own changes.
/// </summary>
public sealed class ReviewFollowsHeadTests {
	[Fact]
	public async Task SwitchingBranch_ClosesTheReview_SoReviewingAgainShowsOnlyTheNewBranch() {
		await using var host = await TestHost.StartAsync(repo => {
			Branch(repo, "topic", "topic.txt");
			TempGitRepo.Run(repo, "checkout", "-q", "main");
			Commit(repo, "main.txt", "main moved on");
			TempGitRepo.Run(repo, "checkout", "-q", "topic");
		});
		var session = host.SelectedSession;
		var opened = await host.DiffAgainstAsync(session, "main");
		Assert.True(opened.GetProperty("ok").GetBoolean(), opened.ToString());

		TempGitRepo.Run(host.RepoRoot, "switch", "-q", "-c", "fresh", "main");

		await Wait.UntilAsync(() => session.Changes.Review is null);
		var reopened = await host.DiffAgainstAsync(session, "main");
		Assert.Equal("No changes against 'main'.", reopened.GetProperty("message").GetString());
	}

	[Theory]
	[InlineData("update-ref refs/remotes/origin/main topic")] // the branch landed, and a fetch brought that in
	[InlineData("switch -q -c fresh main")]
	[InlineData("update-ref -d refs/remotes/origin/main")]
	public async Task AReviewGitMadeObsolete_ClosesWithoutAToast(string git) {
		await using var host = await TestHost.StartAsync(repo => {
			Branch(repo, "topic", "topic.txt");
			TempGitRepo.Run(repo, "update-ref", "refs/remotes/origin/main", "main");
		});
		var session = host.SelectedSession;
		await host.SessionRequestAsync<JsonElement>(session, "commands", "invoke", new { id = CoreCommands.DiffAgainstBranchBase });
		await Wait.UntilAsync(() => session.ReviewHead.Latest?.Review is not null);
		host.Bridge.Clear();

		TempGitRepo.Run(host.RepoRoot, git.Split(' '));

		await Wait.UntilAsync(() => session.Changes.Review is null);
		var asked = await host.DiffAgainstAsync(session, "HEAD");
		Assert.Equal("No changes against 'HEAD'.", asked.GetProperty("message").GetString());
		Assert.Empty(host.Bridge.PostedEvents("notifications", "show"));
	}

	[Fact]
	public async Task MergingTheTarget_MovesTheReviewsMergeBase_SoItsWorkIsNotReviewed() {
		await using var host = await TestHost.StartAsync(repo => {
			Branch(repo, "topic", "topic.txt");
			TempGitRepo.Run(repo, "checkout", "-q", "main");
			Commit(repo, "main.txt", "main moved on");
			TempGitRepo.Run(repo, "checkout", "-q", "topic");
		});
		var session = host.SelectedSession;
		await host.DiffAgainstAsync(session, "main");

		TempGitRepo.Run(host.RepoRoot, "merge", "-q", "--no-edit", "main");

		string mergeBase = TempGitRepo.Run(host.RepoRoot, "rev-parse", "main").Trim();
		await Wait.UntilAsync(() => session.Changes.Review?.MergeBase == mergeBase);
		var files = host.Bridge.LastEvent(session.Address, "review", "changes")!.Value.GetProperty("files")
			.EnumerateArray().Select(file => Path.GetFileName(file.GetProperty("path").GetString())).ToList();
		Assert.Equal(["topic.txt"], files);
	}

	[Fact]
	public async Task ARebaseStoppedOnAConflict_LeavesTheReviewOpen_UntilItFinishesAtTheNewMergeBase() {
		await using var host = await TestHost.StartAsync(repo => {
			Branch(repo, "topic", "shared.txt");
			TempGitRepo.Run(repo, "checkout", "-q", "main");
			Commit(repo, "shared.txt", "main's side");
			TempGitRepo.Run(repo, "checkout", "-q", "topic");
		});
		var session = host.SelectedSession;
		await host.DiffAgainstAsync(session, "main");
		await Wait.UntilAsync(() => session.ReviewHead.Latest?.Review is not null);

		Assert.ThrowsAny<Exception>(() => TempGitRepo.Run(host.RepoRoot, "rebase", "main"));
		await Wait.UntilAsync(() => session.ReviewHead.Latest == ReviewHeadSnapshot.Waiting);
		Assert.NotNull(session.Changes.Review);

		File.WriteAllText(Path.Combine(host.RepoRoot, "shared.txt"), "resolved\n");
		TempGitRepo.Run(host.RepoRoot, "add", "shared.txt");
		TempGitRepo.Run(host.RepoRoot, "-c", "core.editor=true", "rebase", "--continue");

		string mergeBase = TempGitRepo.Run(host.RepoRoot, "rev-parse", "main").Trim();
		await Wait.UntilAsync(() => session.Changes.Review?.MergeBase == mergeBase);
		Assert.Equal("topic", session.Changes.Review!.Branch);
	}

	private static void Branch(string repo, string branch, string file) {
		TempGitRepo.Run(repo, "checkout", "-q", "-b", branch);
		Commit(repo, file, $"{branch} work");
	}

	private static void Commit(string repo, string file, string message) {
		File.WriteAllText(Path.Combine(repo, file), $"{message}\n");
		TempGitRepo.Run(repo, "add", "-A");
		TempGitRepo.Run(repo, "commit", "-q", "-m", message);
	}
}
