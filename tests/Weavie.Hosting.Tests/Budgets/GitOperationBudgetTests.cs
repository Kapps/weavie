using System.Text;
using System.Text.Json;
using Weavie.Core.Review;
using Xunit;
using Xunit.Abstractions;

namespace Weavie.Hosting.Tests;

/// <summary>
/// Work budgets for the git-backed operations a user waits on: opening a review, changing its base, the status
/// poll, a page connecting, and the worktree changing under a session. Each budget is an upper bound on the git
/// processes started and the page messages posted, so a per-file or per-session spawn regression fails on any
/// machine instead of surfacing as "it feels slow" on a large repository.
/// The test output lists every process and message counted, so a failure names what started doing more work.
/// </summary>
public sealed class GitOperationBudgetTests(ITestOutputHelper output) {
	private const int CommittedFiles = 200;
	private const int UncommittedFiles = 20;

	// PERFORMANCE CONTRACT: raising any budget below noticeably requires the user's explicit approval — never raise one
	// just to make a failure pass. Measured 2026-12-23; lower a budget whenever a change makes the operation cheaper.
	private const int OpenReviewGit = 18;
	private const int ReopenReviewGit = 10;
	private const int ChangeBaseGit = 20;
	private const int PollGit = 12;
	private const int ConnectGit = 4;
	private const int FileEditGit = 0;
	private const int CommitGit = 12;
	// With a review open: a file it holds refreshes from disk, one joining reads its before, and a change no fact
	// reported joins once the review's base is checked unmoved.
	private const int HeldEditGit = 0;
	private const int JoiningEditGit = 1;
	private const int ShellEditGit = 4;
	// The review's file list, history, and commits, plus one hash-only diff message per file.
	private const int ReviewMessages = CommittedFiles + 4;
	private const int PollMessages = 1;
	private const int ConnectMessages = 23;
	private const int FileEditMessages = 1;
	private const int CommitMessages = 3;
	private const int ReviewEditMessages = 5;


	[Fact]
	public async Task OpeningAReview() {
		await using var host = await StartAsync();
		using var budget = new OperationBudget(host, output);

		await budget.WithinAsync("open review vs origin/main", () => DiffAgainstAsync(host, "origin/main"),
			OpenReviewGit, ReviewMessages);
	}

	[Fact]
	public async Task ChangingTheReviewBase() {
		await using var host = await StartAsync();
		using var budget = new OperationBudget(host, output);
		await DiffAgainstAsync(host, "origin/main");

		await budget.WithinAsync("change base origin/main -> HEAD", () => DiffAgainstAsync(host, "HEAD"),
			ChangeBaseGit, ReviewMessages);
		await budget.WithinAsync("change base HEAD -> origin/main", () => DiffAgainstAsync(host, "origin/main"),
			ChangeBaseGit, ReviewMessages);
	}

	[Fact]
	public async Task ReopeningTheSameReview() {
		await using var host = await StartAsync();
		using var budget = new OperationBudget(host, output);
		await DiffAgainstAsync(host, "origin/main");

		await budget.WithinAsync("reopen review vs origin/main", () => DiffAgainstAsync(host, "origin/main"),
			ReopenReviewGit, ReviewMessages);
	}

	[Fact]
	public async Task OnePullRequestStatusPoll() {
		await using var host = await StartAsync();
		using var budget = new OperationBudget(host, output);

		await budget.WithinAsync("pull request status poll", () => {
			host.SelectedSession.PullRequestStatus.RequestRefresh();
			return Task.CompletedTask;
		}, lastProcess: "log --format", PollGit, PollMessages);
	}

	[Fact]
	public async Task APageConnecting() {
		await using var host = await StartAsync();
		using var budget = new OperationBudget(host, output);

		await budget.WithinAsync("page connect", host.ConnectAsync, ConnectGit, ConnectMessages);
	}

	[Fact]
	public async Task EditingAFileOnDisk() {
		await using var host = await StartAsync();
		using var budget = new OperationBudget(host, output);

		await budget.WithinAsync("external file edit", () => {
			File.AppendAllText(Path.Combine(host.RepoRoot, FileName(0)), "edited\n");
			return Task.CompletedTask;
		}, FileEditGit, FileEditMessages);
	}

	[Fact]
	public async Task CommittingInTheWorktree() {
		await using var host = await StartAsync();
		using var budget = new OperationBudget(host, output);

		await budget.WithinAsync("commit in worktree", () => {
			TempGitRepo.Run(host.RepoRoot, "commit", "--quiet", "-am", "worktree commit");
			return Task.CompletedTask;
		}, lastProcess: "log --format", CommitGit, CommitMessages);
	}

	[Fact]
	public async Task EditingWithAReviewOpen() {
		await using var host = await StartAsync();
		using var budget = new OperationBudget(host, output);
		await DiffAgainstAsync(host, "HEAD");

		await budget.WithinAsync("agent edit, file in the review", () => AgentEditAsync(host, 0), HeldEditGit, ReviewEditMessages);
		await budget.WithinAsync("agent edit, file joining the review", () => AgentEditAsync(host, 50), JoiningEditGit, ReviewEditMessages);
		await budget.WithinAsync("save, file in the review", () => SaveAsync(host, 1), HeldEditGit, ReviewEditMessages);
		await budget.WithinAsync("save, file joining the review", () => SaveAsync(host, 51), JoiningEditGit, ReviewEditMessages);
		await budget.WithinAsync("shell edit, joining the review", () => {
			File.AppendAllText(Path.Combine(host.RepoRoot, FileName(60)), "shell\n");
			return Task.CompletedTask;
		}, lastProcess: "cat-file", ShellEditGit, ReviewEditMessages);
	}

	private static Task AgentEditAsync(TestHost host, int index) {
		string path = Path.Combine(host.RepoRoot, FileName(index));
		host.SelectedSession.Changes.CaptureBaseline(path);
		File.AppendAllText(path, "agent\n");
		host.SelectedSession.Changes.RecordChange(path);
		return Task.CompletedTask;
	}

	private static Task<JsonElement> SaveAsync(TestHost host, int index) {
		string path = Path.Combine(host.RepoRoot, FileName(index));
		return host.SessionRequestAsync<JsonElement>(host.SelectedSession, "files", "write", new { path, content = File.ReadAllText(path) + "saved\n" });
	}

	private static Task<JsonElement> DiffAgainstAsync(TestHost host, string reference) =>
		host.SessionRequestAsync<JsonElement>(host.SelectedSession, "review", "diffAgainst", new { reference });

	// origin/main holds every file's first version, HEAD changes all of them, and the worktree changes a few more:
	// a branch review spans every file, a HEAD review only the uncommitted ones.
	private static Task<TestHost> StartAsync() {
		// Filled by the preparation, which runs before the host looks its pull request up.
		var pullRequests = new List<PullRequestSummary>();
		return TestHost.StartAsync(
			repo => {
				const string origin = "https://github.com/Kapps/weavie.git";
				string remote = Path.Combine(Path.GetDirectoryName(repo)!, "remote");
				TempGitRepo.Run(Directory.CreateDirectory(remote).FullName, "init", "--quiet", "--bare", "-b", "main");
				TempGitRepo.Run(repo, "remote", "add", "origin", origin);
				TempGitRepo.Run(repo, "config", $"url.{remote}.insteadOf", origin);
				for (int i = 0; i < CommittedFiles; i++) Write(repo, i, "original");
				TempGitRepo.Run(repo, "add", "-A");
				TempGitRepo.Run(repo, "commit", "--quiet", "-m", "base");
				TempGitRepo.Run(repo, "push", "--quiet", "origin", "main");
				TempGitRepo.Run(repo, "symbolic-ref", "refs/remotes/origin/HEAD", "refs/remotes/origin/main");
				string baseSha = TempGitRepo.Run(repo, "rev-parse", "HEAD").Trim();
				for (int i = 0; i < CommittedFiles; i++) Write(repo, i, "branch");
				TempGitRepo.Run(repo, "commit", "--quiet", "-am", "branch");
				pullRequests.Add(new PullRequestSummary {
					Number = 7,
					Title = "Budget branch",
					Author = "Kapps",
					HeadRef = "main",
					HeadSha = TempGitRepo.Run(repo, "rev-parse", "HEAD").Trim(),
					BaseRef = "main",
					BaseSha = baseSha,
					Url = "https://github.com/Kapps/weavie/pull/7",
					IsDraft = false,
					IsFork = false,
					State = PullRequestState.Open,
				});
				for (int i = 0; i < UncommittedFiles; i++) File.AppendAllText(Path.Combine(repo, FileName(i)), "uncommitted\n");
			},
			pullRequests);
	}

	private static string FileName(int index) => $"src/area{index % 10}/file{index}.cs";

	private static void Write(string repo, int index, string version) {
		string path = Path.Combine(repo, FileName(index));
		Directory.CreateDirectory(Path.GetDirectoryName(path)!);
		var text = new StringBuilder();
		for (int line = 0; line < 120; line++) text.Append(line % 7 == 0 ? $"// {version} line {line}\n" : $"int value{line} = {line};\n");
		File.WriteAllText(path, text.ToString());
	}
}
