using System.Text.Json;
using Weavie.Core;
using Weavie.Core.Commands;
using Weavie.Core.Review;
using Weavie.Core.Sessions;
using Weavie.Core.Workspaces;
using Xunit;

namespace Weavie.Hosting.Tests;

// How a repo joins and leaves a workspace, and what happens to its sessions when it can't be reached.
public sealed partial class HostCoreMultiRepoTests {
	[Fact]
	public async Task ARepoJoinsWithItsFirstSessionAndLeavesWithItsLast() {
		await using var host = await StartWithInfraAsync(_ => { });
		string infra = InfraOf(host.RepoRoot);

		// A path relative to the session it is typed in names the repo.
		Assert.True((await host.CreateSessionAsync(
			new NewSessionRequest { Branch = "deploy", Repo = Path.Combine("..", "infra"), Base = "main" })).Ok);
		Assert.Equal([infra, host.RepoRoot], (await HelloReposAsync(host)).Order());

		host.SelectWorkspaceSession();
		Assert.True((await host.DeleteSessionAsync(
			InfraEntry(host, "deploy").GetProperty("id").GetString()!, force: false, classify: false)).Ok);
		await Wait.UntilAsync(() => !host.SessionLabels.Contains("deploy"));
		Assert.Equal([host.RepoRoot], await HelloReposAsync(host));
	}

	[Fact]
	public async Task ASessionStartedFromAnotherWorkspaceStaysOutOfItsReposOwnWindow() {
		await using var host = await StartWithInfraAsync(infra => TempGitRepo.Run(infra, "worktree", "add", "-b", "rollout", "../infra-rollout"));
		string infra = InfraOf(host.RepoRoot);
		Assert.True((await CreateInInfraAsync(host, "deploy")).Ok);

		await host.OpenAsync(new Workspace.Local(infra));
		Assert.Contains("rollout", host.SessionLabels);
		Assert.DoesNotContain("deploy", host.SessionLabels);

		// Its branch still opens here when asked for, as after the other workspace is gone.
		Assert.True((await host.CreateSessionAsync(new NewSessionRequest { Branch = "deploy", Existing = true })).Ok);
		Assert.Contains("deploy", host.SessionLabels);
	}

	[Fact]
	public async Task AWindowOpensWhenAnotherWorkspacesSessionsCantBeRead() {
		await using var host = await StartWithInfraAsync(_ => { });
		string infra = InfraOf(host.RepoRoot);
		Assert.True((await CreateInInfraAsync(host, "deploy")).Ok);
		await host.OpenAsync(new Workspace.Local(infra));

		string sessions = WeaviePaths.WorkspaceSessionsFile(WorkspaceId.ForPath(host.RepoRoot));
		using var unreadable = new FileStream(sessions, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
		await host.OpenAsync(new Workspace.Local(infra));
		Assert.Contains("deploy", host.SessionLabels);
	}

	[Fact]
	public async Task ARestartRestoresSeveralSessionsOfOneRepoIntoThatOneRepo() {
		await using var host = await StartWithInfraAsync(_ => { });
		Assert.True((await CreateInInfraAsync(host, "deploy")).Ok);
		Assert.True((await CreateInInfraAsync(host, "rollout")).Ok);
		string infra = InfraOf(host.RepoRoot);

		await host.RestartAsync();
		Assert.True(InfraEntry(host, "deploy").GetProperty("loaded").GetBoolean());
		Assert.True(InfraEntry(host, "rollout").GetProperty("loaded").GetBoolean());

		// The repo stays in the workspace while one of its sessions does.
		host.SelectWorkspaceSession();
		Assert.True((await host.DeleteSessionAsync(
			InfraEntry(host, "deploy").GetProperty("id").GetString()!, force: false, classify: false)).Ok);
		await Wait.UntilAsync(() => !host.SessionLabels.Contains("deploy"));
		Assert.Equal([infra, host.RepoRoot], (await HelloReposAsync(host)).Order());
	}

	[Fact]
	public async Task AForgottenRepoIsNoLongerOfferedAndOneWithASessionIsKept() {
		await using var host = await StartWithInfraAsync(_ => { });
		string home = Path.GetFileName(host.RepoRoot);
		Assert.True((await CreateInInfraAsync(host, "deploy")).Ok);
		Task<JsonElement> Forget() => host.HostRequestAsync<JsonElement>(
			"sessions", "invoke", new { id = SessionCommands.ForgetRepo, args = new { repo = InfraOf(host.RepoRoot) } });

		Assert.Contains("has a session in this workspace", (await Forget()).GetProperty("error").GetString());

		host.SelectWorkspaceSession();
		Assert.True((await host.DeleteSessionAsync(
			InfraEntry(host, "deploy").GetProperty("id").GetString()!, force: false, classify: false)).Ok);
		await Wait.UntilAsync(() => !host.SessionLabels.Contains("deploy"));
		Assert.True((await Forget()).GetProperty("ok").GetBoolean());
		Assert.Equal([home], await OfferedReposAsync(host));

		await host.RestartAsync();
		Assert.Equal([home], await OfferedReposAsync(host));
	}

	[Fact]
	public async Task ARepoTheWorkspaceHasUsedIsStillOfferedAfterItsLastSessionAndARestart() {
		await using var host = await StartWithInfraAsync(_ => { });
		string home = Path.GetFileName(host.RepoRoot);
		Assert.Equal([home], await OfferedReposAsync(host));

		Assert.True((await CreateInInfraAsync(host, "deploy")).Ok);
		Assert.Equal([home, "infra"], host.Bridge.LastEvent("repos", "known")!.Value.EnumerateArray()
			.Select(repo => repo.GetProperty("label").GetString()));

		host.SelectWorkspaceSession();
		Assert.True((await host.DeleteSessionAsync(
			InfraEntry(host, "deploy").GetProperty("id").GetString()!, force: false, classify: false)).Ok);
		await host.RestartAsync();
		Assert.Equal([home, "infra"], await OfferedReposAsync(host));

		// A repo whose folder is gone is no longer offered.
		await host.RestartAsync(() => Directory.Delete(InfraOf(host.RepoRoot), recursive: true));
		Assert.Equal([home], await OfferedReposAsync(host));
	}

	[Fact]
	public async Task ASessionGitCannotPlaceStaysListedUnloadedAndReturnsToItsRepoWhenItIsBack() {
		await using var host = await StartWithInfraAsync(_ => { });
		Assert.True((await CreateInInfraAsync(host, "deploy")).Ok);
		string worktree = InfraEntry(host, "deploy").GetProperty("worktree").GetString()!;
		string infra = InfraOf(host.RepoRoot);
		string away = infra + "-away";

		// The repository is unreachable while its worktree is still on disk.
		await host.RestartAsync(() => Directory.Move(infra, away));
		Assert.Equal(worktree, host.CatalogEntry("deploy").GetProperty("repo").GetString());
		Assert.False(host.CatalogEntry("deploy").GetProperty("loaded").GetBoolean());
		Assert.True(Toasted(host, "The session 'deploy' can't find its repository"));
		Assert.False(Toasted(host, "Couldn't restore the session"));
		var load = await host.HostRequestAsync<JsonElement>("sessions", "invoke", new {
			id = SessionCommands.LoadSession,
			args = new { id = host.CatalogEntry("deploy").GetProperty("id").GetString() },
		});
		Assert.Contains("can't find its repository, so it can't be loaded", load.GetProperty("error").GetString());
		// It is still a session, so its workflow documents stay owned.
		Assert.False(Toasted(host, "automatic cleanup is stopped"));

		// It comes back as it was saved: in its repo, and loaded.
		await host.RestartAsync(() => Directory.Move(away, infra));
		Assert.Equal(infra, InfraEntry(host, "deploy").GetProperty("repo").GetString());
		Assert.True(InfraEntry(host, "deploy").GetProperty("loaded").GetBoolean());
	}

	// A branch with no commit yet has no name git can report, and its worktree is still its repo's.
	[Fact]
	public async Task ASessionOnABranchGitCannotNameStaysInItsRepo() {
		await using var host = await StartWithInfraAsync(_ => { });
		Assert.True((await CreateInInfraAsync(host, "deploy")).Ok);
		string worktree = InfraEntry(host, "deploy").GetProperty("worktree").GetString()!;

		await host.RestartAsync(() => TempGitRepo.Run(worktree, "checkout", "--quiet", "--orphan", "unborn"));

		Assert.Equal(InfraOf(host.RepoRoot), InfraEntry(host, "deploy").GetProperty("repo").GetString());
		Assert.False(Toasted(host, "can't find its repository"));
	}

	[Fact]
	public async Task ASessionWhoseRepositoryIsGoneCanBeDeletedAndItsFolderIsKept() {
		await using var host = await StartWithInfraAsync(_ => { });
		Assert.True((await CreateInInfraAsync(host, "deploy")).Ok);
		string worktree = InfraEntry(host, "deploy").GetProperty("worktree").GetString()!;
		await host.RestartAsync(() => Directory.Delete(InfraOf(host.RepoRoot), recursive: true));

		host.SelectWorkspaceSession();
		Assert.True((await host.DeleteSessionAsync(
			host.CatalogEntry("deploy").GetProperty("id").GetString()!, force: false, classify: false)).Ok);
		await Wait.UntilAsync(() => !host.SessionLabels.Contains("deploy"));
		Assert.True(Directory.Exists(worktree));

		host.Bridge.Clear();
		await host.RestartAsync();
		Assert.DoesNotContain("deploy", host.SessionLabels);
		Assert.False(Toasted(host, "can't find its repository"));
	}

	[Fact]
	public async Task AVanishedWorktreeInAnotherRepoClosesItsSessionEvenWhenTheRepoIsGone() {
		await using var host = await StartWithInfraAsync(_ => { });
		Assert.True((await CreateInInfraAsync(host, "deploy")).Ok);
		var session = host.Session(InfraEntry(host, "deploy").GetProperty("id").GetString()!);
		string worktree = session.WorkspaceRoot;

		Directory.Delete(InfraOf(host.RepoRoot), recursive: true);
		Directory.Delete(worktree, recursive: true);
		Assert.False(await host.RequestFileListAsync(session));

		await Wait.UntilAsync(() => Toasted(host, $"Session 'infra / deploy' was closed: its worktree {worktree} no longer exists."));
		Assert.DoesNotContain("deploy", host.SessionLabels);
		Assert.False(Toasted(host, "Couldn't close session"));
	}

	private static readonly PullRequestSummary Rollout = new() {
		Number = 9,
		Title = "Rollout",
		Author = "Kapps",
		HeadRef = "rollout",
		HeadSha = string.Empty,
		BaseRef = "main",
		BaseSha = string.Empty,
		Url = "ignored",
		IsDraft = false,
		IsFork = false,
		State = PullRequestState.Open,
	};

	private static readonly object InfraUrl = new { number = 9, owner = "Acme", repo = "infra" };

	private static StaticPullRequestProvider RolloutForge() => new([Rollout], [], new ForgeUser("kapps", string.Empty));

	private static void AddMonoOrigin(string home) =>
		TempGitRepo.Run(home, "remote", "add", "origin", "git@github.com:acme/mono.git");

	// Infra is acme/infra with a session on "deploy" and a "rollout" branch for PR #9.
	private static async Task<TestHost> StartWithRolloutAsync(StaticPullRequestProvider forge, Action<string> prepareHome) {
		var host = await TestHost.StartAsync(
			home => {
				prepareHome(home);
				PrepareInfra(home, infra => {
					TempGitRepo.Run(infra, "remote", "add", "origin", "git@github.com:acme/infra.git");
					TempGitRepo.Run(infra, "branch", "deploy");
					TempGitRepo.Run(infra, "branch", "rollout");
				});
			},
			forge);
		Assert.True((await host.CreateSessionAsync(
			new NewSessionRequest { Branch = "deploy", Repo = InfraOf(host.RepoRoot), Existing = true })).Ok);
		return host;
	}

	// Its diff needs the unreachable origin, so the open reports that; the session is what is under test.
	private static async Task AssertOpensRolloutInInfraAsync(TestHost host, HostSession source, object reference) {
		await host.SessionRequestAsync<JsonElement>(source, "pullRequests", "open", reference);

		Assert.True(InfraEntry(host, "rollout").GetProperty("loaded").GetBoolean());
		Assert.Empty(TempGitRepo.Run(host.RepoRoot, "branch", "--list", "rollout").Trim());
	}

	[Fact]
	public async Task OpeningAPullRequestFromASessionOpensItInThatSessionsRepo() {
		await using var host = await StartWithRolloutAsync(RolloutForge(), AddMonoOrigin);
		var session = host.Session(InfraEntry(host, "deploy").GetProperty("id").GetString()!);

		await AssertOpensRolloutInInfraAsync(host, session, new { number = 9, owner = "", repo = "" });
	}

	[Fact]
	public async Task AUrlOfAnotherOfTheWorkspacesReposOpensThere() {
		var forge = RolloutForge();
		await using var host = await StartWithRolloutAsync(forge, AddMonoOrigin);

		var resolved = await host.SessionRequestAsync<JsonElement>(host.WorkspaceSession, "pullRequests", "resolve", InfraUrl);
		await AssertOpensRolloutInInfraAsync(host, host.WorkspaceSession, InfraUrl);

		Assert.Equal("Rollout", resolved.GetProperty("title").GetString());
		Assert.Equal(["acme/infra", "acme/infra"], forge.Lookups.Select(repo => $"{repo.Owner}/{repo.Name}"));
	}

	[Fact]
	public async Task AUrlOfARememberedRepoWithNoSessionOpensThere() {
		await using var host = await StartWithRolloutAsync(RolloutForge(), AddMonoOrigin);
		Assert.True((await host.DeleteSessionAsync(
			InfraEntry(host, "deploy").GetProperty("id").GetString()!, force: false, classify: false)).Ok);

		await AssertOpensRolloutInInfraAsync(host, host.WorkspaceSession, InfraUrl);
	}

	[Fact]
	public async Task AUrlOpensInItsRepoFromASessionWhoseRepoHasNoGitHubOrigin() {
		await using var host = await StartWithRolloutAsync(RolloutForge(), _ => { });

		await AssertOpensRolloutInInfraAsync(host, host.WorkspaceSession, InfraUrl);
	}

	[Fact]
	public async Task AUrlOfARepoTheWorkspaceLacksIsRefused() {
		await using var host = await StartWithRolloutAsync(RolloutForge(), AddMonoOrigin);

		var refused = await host.SessionRequestAsync<JsonElement>(
			host.WorkspaceSession, "pullRequests", "open", new { number = 9, owner = "acme", repo = "other" });

		Assert.False(refused.GetProperty("ok").GetBoolean());
		Assert.Equal(
			"PR #9 is in acme/other, which isn't a repository of this workspace.", refused.GetProperty("error").GetString());
		Assert.DoesNotContain("rollout", host.SessionLabels);
	}

	[Fact]
	public async Task OpeningABranchGoesToTheWorktreeGitHasItOnNotToALabel() {
		await using var host = await StartWithInfraAsync(_ => { });
		Assert.True((await CreateInInfraAsync(host, "deploy")).Ok);
		var first = host.Session(InfraEntry(host, "deploy").GetProperty("id").GetString()!);
		// The session's agent moves its worktree to another branch; its label still says "deploy".
		TempGitRepo.Run(first.WorkspaceRoot, "switch", "--quiet", "-c", "rollout");

		Assert.True((await host.CreateSessionAsync(
			new NewSessionRequest { Branch = "deploy", Repo = InfraOf(host.RepoRoot), Existing = true })).Ok);

		var onDeploy = Assert.Single(host.SessionCatalog, entry =>
			entry.GetProperty("repoLabel").GetString() == "infra"
			&& TempGitRepo.Run(entry.GetProperty("worktree").GetString()!, "branch", "--show-current").Trim() == "deploy");
		Assert.NotEqual(first.SlotId, onDeploy.GetProperty("id").GetString());
	}

	[Fact]
	public async Task ReposSharingAFolderNameAreLabelledByTheirParentToo() {
		await using var host = await TestHost.StartAsync(home =>
			TempGitRepo.InitCommitted(Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(home)!, "nested", "repo")).FullName));
		string nested = Path.Combine(Path.GetDirectoryName(host.RepoRoot)!, "nested", "repo");

		Assert.True((await host.CreateSessionAsync(new NewSessionRequest { Branch = "deploy", Repo = nested, Base = "main" })).Ok);

		Assert.Equal("nested/repo", host.CatalogEntry("deploy").GetProperty("repoLabel").GetString());
		Assert.Equal(
			$"{Path.GetFileName(Path.GetDirectoryName(host.RepoRoot))}/repo",
			host.CatalogEntry("main").GetProperty("repoLabel").GetString());
	}
}
