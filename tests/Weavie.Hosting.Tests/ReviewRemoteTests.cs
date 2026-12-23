using System.Text.Json;
using Weavie.Core.Commands;
using Weavie.Core.Review;
using Xunit;

namespace Weavie.Hosting.Tests;

/// <summary>
/// A review stays current with its remote: the branch it compares with is fetched when it opens, and a pull request's
/// checkout is told when the pull request moved on and pulls it without losing anything made here.
/// </summary>
public sealed class ReviewRemoteTests {
	private const string Origin = "https://github.com/Kapps/weavie.git";
	private const string PullBranch = "feature";

	[Fact]
	public async Task ReviewingAStaleRemoteBranch_FetchesIt_AndDropsWhatIsAlreadyOnIt() {
		await using var host = await TestHost.StartAsync(StaleBase);
		var session = host.SelectedSession;

		var opened = await DiffAgainstAsync(host, "origin/main");

		Assert.Equal("opened", opened.GetProperty("outcome").GetString());
		await Wait.UntilAsync(() => Rows(host).SequenceEqual(["topic.txt"]));
		var changes = host.Bridge.LastEvent(session.Address, "review", "changes")!.Value.GetProperty("base");
		Assert.Equal("origin/main", changes.GetProperty("target").GetString());
		Assert.Equal(TempGitRepo.Run(host.RepoRoot, "rev-parse", "origin/main").Trim(), changes.GetProperty("commit").GetString());
		var fetched = await BaseAsync(host, "fetched");
		Assert.Equal("origin/main", fetched.GetProperty("target").GetString());
	}

	[Fact]
	public async Task AFetchThatFails_KeepsTheReviewAndSaysWhy_AndCheckingAgainRetries() {
		await using var host = await TestHost.StartAsync(repo => {
			StaleBase(repo);
			Directory.Move(Remote(repo), Remote(repo) + ".gone");
		});

		await DiffAgainstAsync(host, "origin/main");

		var failed = await BaseAsync(host, "failed");
		Assert.NotEmpty(failed.GetProperty("error").GetString()!);
		Assert.Equal(["merged.txt", "topic.txt"], Rows(host));

		Directory.Move(Remote(host.RepoRoot) + ".gone", Remote(host.RepoRoot));
		var retried = await host.InvokeClientCommandAsync(CoreCommands.ReviewCheckUpdates, new { });

		Assert.True(retried.Ok, retried.Error);
		await Wait.UntilAsync(() => Rows(host).SequenceEqual(["topic.txt"]));
	}

	[Fact]
	public async Task ALocalTarget_IsNeverFetched() {
		await using var host = await TestHost.StartAsync(StaleBase);

		await DiffAgainstAsync(host, "main");
		await Wait.UntilAsync(() => host.SelectedSession.PullRequestStatus.Latest is not null);
		var refused = await host.InvokeClientCommandAsync(CoreCommands.ReviewCheckUpdates, new { });

		Assert.Equal("There's no pull request or remote branch to check.", refused.Error);
		Assert.Empty(host.Bridge.PostedEvents(host.SelectedSession.Address, "review", "base"));
	}

	[Fact]
	public async Task ARestoredReview_FetchesItsBase() {
		await using var host = await TestHost.StartAsync(repo => {
			StaleBase(repo);
			TempGitRepo.Run(repo, "push", "--quiet", "--force", "origin", "topic~2:main");
		});
		await DiffAgainstAsync(host, "origin/main");
		await BaseAsync(host, "fetched");
		Assert.Equal(["merged.txt", "topic.txt"], Rows(host));

		await host.RestartAsync(() => {
			TempGitRepo.Run(host.RepoRoot, "push", "--quiet", "origin", "topic~1:main");
			TempGitRepo.Run(host.RepoRoot, "update-ref", "refs/remotes/origin/main", "topic~2");
		});

		await Wait.UntilAsync(() => Rows(host).SequenceEqual(["topic.txt"]));
	}

	[Fact]
	public async Task APullRequestThatMovedOn_IsPulledIntoTheOpenReview() {
		var pullRequests = new List<PullRequestSummary>();
		await using var host = await StartOnPullRequestAsync(pullRequests);
		await SyncAsync(host, sync => Stands(sync, behind: 0, own: 0, forcePushed: false) && Revision(sync) == Head(host));
		await DiffAgainstAsync(host, "origin/main");

		string head = AuthorPushes(host, pullRequests, author => Commit(author, "more.txt", "more"));
		host.SessionEvent(host.SelectedSession, "pullRequests", "refresh", new { });
		var behind = await SyncAsync(host, sync => Stands(sync, behind: 1, own: 0, forcePushed: false));
		Assert.Equal(head, behind.GetProperty("head").GetString());
		Assert.True(behind.GetProperty("standing").GetProperty("canPull").GetBoolean());

		await PullAsync(host, head, error: null);

		await SyncAsync(host, sync => Revision(sync) == head && Stands(sync, behind: 0, own: 0, forcePushed: false));
		await Wait.UntilAsync(() => Rows(host).SequenceEqual(["feature.txt", "more.txt"]));
	}

	[Fact]
	public async Task CheckingForUpdates_FindsNewCommits_WithNoReviewOpen() {
		var pullRequests = new List<PullRequestSummary>();
		await using var host = await StartOnPullRequestAsync(pullRequests);
		await SyncAsync(host, sync => Revision(sync) == Head(host));
		AuthorPushes(host, pullRequests, author => Commit(author, "more.txt", "more"));

		var asked = await host.InvokeClientCommandAsync(CoreCommands.ReviewCheckUpdates, new { });

		Assert.True(asked.Ok, asked.Error);
		await SyncAsync(host, sync => Stands(sync, behind: 1, own: 0, forcePushed: false));
	}

	[Fact]
	public async Task AnotherBranchCheckedOut_IsNeitherPulledOverNorTakenForThePullRequests() {
		var pullRequests = new List<PullRequestSummary>();
		await using var host = await StartOnPullRequestAsync(pullRequests);
		string pulled = Head(host);
		await SyncAsync(host, sync => Revision(sync) == pulled);
		string head = AuthorPushes(host, pullRequests, author => TempGitRepo.Run(author, "commit", "--quiet", "--amend", "-m", "rewritten"));
		host.SessionEvent(host.SelectedSession, "pullRequests", "refresh", new { });
		await SyncAsync(host, sync => Stands(sync, behind: 1, own: 0, forcePushed: true));

		TempGitRepo.Run(host.RepoRoot, "switch", "--quiet", "-c", "try");
		string mine = Commit(host.RepoRoot, "mine.txt", "mine");
		var refused = await host.SessionRequestAsync<JsonElement>(host.SelectedSession, "pullRequests", "pull", new { head });

		Assert.False(refused.GetProperty("ok").GetBoolean(), refused.ToString());
		Assert.Equal(mine, Head(host));
		await SyncAsync(host, sync => sync.GetProperty("standing").ValueKind == JsonValueKind.Null);
		await Wait.UntilAsync(() => host.SelectedSession.PullRequestStatus.Latest is { Branch: "try", PullRequest: null });
		Assert.Equal(pulled, TempGitRepo.Run(host.RepoRoot, "config", $"branch.{PullBranch}.weavie-pr-head").Trim());
	}

	[Fact]
	public async Task AForcePushedPullRequest_IsPulled_UntilThereAreCommitsMadeHere() {
		var pullRequests = new List<PullRequestSummary>();
		await using var host = await StartOnPullRequestAsync(pullRequests);
		await SyncAsync(host, sync => Revision(sync) == Head(host));

		string head = AuthorPushes(host, pullRequests, author => TempGitRepo.Run(author, "commit", "--quiet", "--amend", "-m", "rewritten"));
		host.SessionEvent(host.SelectedSession, "pullRequests", "refresh", new { });
		await SyncAsync(host, sync => Stands(sync, behind: 1, own: 0, forcePushed: true));
		await PullAsync(host, head, error: null);
		Assert.Equal(head, Head(host));

		Commit(host.RepoRoot, "mine.txt", "mine");
		string rewritten = AuthorPushes(host, pullRequests, author => TempGitRepo.Run(author, "commit", "--quiet", "--amend", "-m", "again"));
		host.SessionEvent(host.SelectedSession, "pullRequests", "refresh", new { });
		await SyncAsync(host, sync => Stands(sync, behind: 1, own: 1, forcePushed: true));
		await PullAsync(host, rewritten, "Couldn't pull PR #42: 1 of this branch's commits aren't on it. Push or rebase them first.");
	}

	[Fact]
	public async Task APullOverUncommittedEdits_IsRefusedNamingThem() {
		var pullRequests = new List<PullRequestSummary>();
		await using var host = await StartOnPullRequestAsync(pullRequests);
		await SyncAsync(host, sync => Revision(sync) == Head(host));
		string head = AuthorPushes(host, pullRequests, author => Commit(author, "feature.txt", "theirs"));
		File.WriteAllText(Path.Combine(host.RepoRoot, "feature.txt"), "edited here\n");

		await PullAsync(host, head,
			"Couldn't pull PR #42: it changes files with uncommitted edits: feature.txt. Commit or stash them first.");

		Assert.Equal("edited here\n", File.ReadAllText(Path.Combine(host.RepoRoot, "feature.txt")));
	}

	[Fact]
	public async Task OpeningAPullRequestAgain_StartsAtItsHead_WhenNothingHereWouldBeLost() {
		var pullRequests = new List<PullRequestSummary>();
		await using var host = await StartOnPullRequestAsync(pullRequests);
		TempGitRepo.Run(host.RepoRoot, "switch", "--quiet", "main");
		string head = AuthorPushes(host, pullRequests, author => Commit(author, "more.txt", "more"));

		await OpenAsync(host);

		Assert.Equal(head, TempGitRepo.Run(host.RepoRoot, "rev-parse", PullBranch).Trim());
	}

	[Fact]
	public async Task OpeningAPullRequestAgain_LeavesABranchWithItsOwnCommits() {
		var pullRequests = new List<PullRequestSummary>();
		await using var host = await StartOnPullRequestAsync(pullRequests);
		string own = Commit(host.RepoRoot, "mine.txt", "mine");
		TempGitRepo.Run(host.RepoRoot, "switch", "--quiet", "main");
		AuthorPushes(host, pullRequests, author => Commit(author, "more.txt", "more"));

		await OpenAsync(host);

		Assert.Equal(own, TempGitRepo.Run(host.RepoRoot, "rev-parse", PullBranch).Trim());
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task OpeningAForksPullRequest_LeavesALocalBranchOfThatName_AndSaysWhenItDiffers(bool differs) {
		var pullRequests = new List<PullRequestSummary>();
		await using var host = await StartOnPullRequestAsync(pullRequests);
		string before = Head(host);
		TempGitRepo.Run(host.RepoRoot, "switch", "--quiet", "main");
		if (differs) AuthorPushes(host, pullRequests, author => Commit(author, "more.txt", "more"));
		pullRequests[0] = pullRequests[0] with { IsFork = true };

		var opened = await host.SessionRequestAsync<JsonElement>(
			host.SelectedSession, "pullRequests", "open", new { number = 42, owner = "Kapps", repo = "weavie" });

		Assert.Equal(before, TempGitRepo.Run(host.RepoRoot, "rev-parse", PullBranch).Trim());
		Assert.Equal(
			differs
				? "Opened your branch 'feature', which isn't at PR #42's latest commit. Weavie doesn't move a branch for a pull request from a fork."
				: null,
			opened.GetProperty("message").GetString());
		Assert.True(opened.GetProperty("ok").GetBoolean(), opened.ToString());
		var session = host.Session(opened.GetProperty("data").GetProperty("id").GetString()!);
		await Wait.UntilAsync(() => session.PullRequestStatus.Latest is { Branch: PullBranch, PullRequest: null, Error: null });
	}

	[Fact]
	public async Task OpeningAPullRequestASessionHolds_NeverMovesIt() {
		var pullRequests = new List<PullRequestSummary>();
		await using var host = await StartOnPullRequestAsync(pullRequests);
		string before = Head(host);
		AuthorPushes(host, pullRequests, author => Commit(author, "more.txt", "more"));

		await OpenAsync(host);

		Assert.Equal(before, Head(host));
		await SyncAsync(host, sync => Stands(sync, behind: 1, own: 0, forcePushed: false));
	}

	[Fact]
	public async Task AnUnreachableRemote_StillOpensALocalBranch_AndEveryCheckSaysItFailed() {
		var pullRequests = new List<PullRequestSummary>();
		await using var host = await StartOnPullRequestAsync(pullRequests);
		TempGitRepo.Run(host.RepoRoot, "switch", "--quiet", "main");
		AuthorPushes(host, pullRequests, author => Commit(author, "more.txt", "more"));
		Directory.Move(Remote(host.RepoRoot), Remote(host.RepoRoot) + ".gone");

		await OpenAsync(host);

		var opened = host.Session(host.SessionCatalog.Single(entry => entry.GetProperty("worktree").GetString() is { } worktree
			&& worktree != host.RepoRoot && TempGitRepo.Run(worktree, "branch", "--show-current").Trim() == PullBranch).GetProperty("id").GetString()!);
		var failed = await LastAsync(host, opened, "pullRequests", "sync", sync => sync.GetProperty("failures").GetInt32() > 0);
		Assert.NotEmpty(failed.GetProperty("error").GetString()!);
		host.SessionEvent(opened, "pullRequests", "refresh", new { });
		await LastAsync(host, opened, "pullRequests", "sync", sync => sync.GetProperty("failures").GetInt32() > failed.GetProperty("failures").GetInt32());
	}

	// topic holds what origin's main already merged, while the local copy of origin/main is from before that.
	private static void StaleBase(string repo) {
		AddOrigin(repo);
		string stale = TempGitRepo.Run(repo, "rev-parse", "HEAD").Trim();
		TempGitRepo.Run(repo, "switch", "--quiet", "-c", "topic");
		Commit(repo, "merged.txt", "merged");
		TempGitRepo.Run(repo, "push", "--quiet", "origin", "topic:main");
		Commit(repo, "topic.txt", "topic");
		TempGitRepo.Run(repo, "update-ref", "refs/remotes/origin/main", stale);
	}

	// The list is filled by prepareRepo, which runs before the host (and its pull request lookup) starts.
	private static Task<TestHost> StartOnPullRequestAsync(List<PullRequestSummary> pullRequests) => TestHost.StartAsync(
		repo => {
			AddOrigin(repo);
			string baseSha = TempGitRepo.Run(repo, "rev-parse", "HEAD").Trim();
			TempGitRepo.Run(repo, "push", "--quiet", "-u", "origin", "main");
			TempGitRepo.Run(repo, "switch", "--quiet", "-c", PullBranch);
			string head = Commit(repo, "feature.txt", "feature");
			TempGitRepo.Run(repo, "push", "--quiet", "origin", PullBranch);
			pullRequests.Add(new PullRequestSummary {
				Number = 42,
				Title = "Feature",
				Author = "ann",
				HeadRef = PullBranch,
				BaseRef = "main",
				BaseSha = baseSha,
				Url = "u",
				HeadSha = head,
				IsDraft = false,
				IsFork = false,
				State = PullRequestState.Open,
			});
		},
		pullRequests);

	private static void AddOrigin(string repo) {
		TempGitRepo.Run(Directory.CreateDirectory(Remote(repo)).FullName, "init", "--quiet", "--bare", "-b", "main");
		TempGitRepo.Run(repo, "remote", "add", "origin", Origin);
		TempGitRepo.Run(repo, "config", $"url.{Remote(repo)}.insteadOf", Origin);
	}

	private static string Remote(string repo) => Path.Combine(Path.GetDirectoryName(repo)!, "remote");

	// The pull request's author changes it from their own clone, and the forge reports its new head.
	private static string AuthorPushes(TestHost host, List<PullRequestSummary> pullRequests, Action<string> change) {
		string author = Path.Combine(Path.GetDirectoryName(host.RepoRoot)!, $"author-{Guid.NewGuid():N}");
		TempGitRepo.Run(host.RepoRoot, "clone", "--quiet", "--branch", PullBranch, Remote(host.RepoRoot), author);
		TempGitRepo.Run(author, "config", "user.email", TempGitRepo.AuthorEmail);
		TempGitRepo.Run(author, "config", "user.name", "Ann");
		change(author);
		TempGitRepo.Run(author, "push", "--quiet", "--force", "origin", PullBranch);
		string head = TempGitRepo.Run(author, "rev-parse", "HEAD").Trim();
		pullRequests[0] = pullRequests[0] with { HeadSha = head };
		return head;
	}

	private static string Commit(string cwd, string file, string content) {
		File.WriteAllText(Path.Combine(cwd, file), content + "\n");
		TempGitRepo.Run(cwd, "add", "-A");
		TempGitRepo.Run(cwd, "commit", "--quiet", "-m", file);
		return TempGitRepo.Run(cwd, "rev-parse", "HEAD").Trim();
	}

	private static async Task OpenAsync(TestHost host) {
		var opened = await host.SessionRequestAsync<JsonElement>(
			host.SelectedSession, "pullRequests", "open", new { number = 42, owner = "Kapps", repo = "weavie" });
		Assert.True(opened.GetProperty("ok").GetBoolean(), opened.ToString());
	}

	private static async Task PullAsync(TestHost host, string head, string? error) {
		var pulled = await host.SessionRequestAsync<JsonElement>(host.SelectedSession, "pullRequests", "pull", new { head });
		Assert.Equal(error, pulled.GetProperty("error").GetString());
	}

	private static Task<JsonElement> DiffAgainstAsync(TestHost host, string reference) =>
		host.SessionRequestAsync<JsonElement>(host.SelectedSession, "review", "diffAgainst", new { reference });

	private static Task<JsonElement> BaseAsync(TestHost host, string fetch) => LastAsync(
		host, host.SelectedSession, "review", "base", state => state.GetProperty("fetch").GetString() == fetch);

	private static Task<JsonElement> SyncAsync(TestHost host, Func<JsonElement, bool> matches) =>
		LastAsync(host, host.SelectedSession, "pullRequests", "sync", matches);

	private static async Task<JsonElement> LastAsync(
		TestHost host, HostSession session, string feature, string name, Func<JsonElement, bool> matches) =>
		await Wait.ForAsync(() => host.Bridge.LastEvent(session.Address, feature, name) is { } last && matches(last) ? last : (JsonElement?)null);

	private static bool Stands(JsonElement sync, int behind, int own, bool forcePushed) =>
		sync.GetProperty("standing") is { ValueKind: JsonValueKind.Object } standing
		&& standing.GetProperty("behind").GetInt32() == behind
		&& standing.GetProperty("own").GetInt32() == own
		&& standing.GetProperty("forcePushed").GetBoolean() == forcePushed;

	private static string? Revision(JsonElement sync) => sync.GetProperty("revision").GetString();

	private static string Head(TestHost host) => TempGitRepo.Run(host.RepoRoot, "rev-parse", "HEAD").Trim();

	private static string[] Rows(TestHost host) =>
		host.Bridge.LastEvent(host.SelectedSession.Address, "review", "changes") is { } changes
			? [.. changes.GetProperty("files").EnumerateArray().Select(file => file.GetProperty("name").GetString()!).Order()]
			: [];
}
