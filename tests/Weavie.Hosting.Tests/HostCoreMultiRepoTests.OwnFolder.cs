using System.Text.Json;
using Weavie.Core.Sessions;
using Xunit;

namespace Weavie.Hosting.Tests;

// A session on a repository's own folder, not a worktree: the home folder's, or an added repo's.
public sealed partial class HostCoreMultiRepoTests {
	private static JsonElement OnFolder(TestHost host, string folder) =>
		Assert.Single(host.SessionCatalog, entry => entry.GetProperty("worktree").GetString() == folder);

	[Fact]
	public async Task TheBranchListNamesTheReposOwnFolderAndTheBranchCheckedOutThere() {
		await using var host = await StartWithInfraAsync(infra => TempGitRepo.Run(infra, "branch", "infra-only"));

		var choices = await host.HostRequestAsync<JsonElement>(
			"git", "branches", new { sourceId = (string?)null, repo = InfraOf(host.RepoRoot) });

		Assert.Equal(InfraOf(host.RepoRoot), choices.GetProperty("folder").GetProperty("path").GetString());
		Assert.Equal("main", choices.GetProperty("folder").GetProperty("branch").GetString());
		// The folder's branch is opened through the folder, so it is not listed a second time.
		Assert.Equal(["infra-only"], await BranchesAsync(host, InfraOf(host.RepoRoot)));
	}

	[Fact]
	public async Task AnAddedReposOwnFolderHostsASessionThatSurvivesARestartAndKeepsItsFolderWhenDeleted() {
		await using var host = await StartWithInfraAsync(_ => { });
		string infra = InfraOf(host.RepoRoot);

		var opened = await host.CreateSessionAsync(new NewSessionRequest { Repo = infra, Folder = true });

		Assert.True(opened.Ok, opened.Error);
		var entry = OnFolder(host, infra);
		Assert.Equal("main", entry.GetProperty("label").GetString());
		Assert.Equal("infra", entry.GetProperty("repoLabel").GetString());
		Assert.False(entry.GetProperty("external").GetBoolean());
		Assert.Contains(infra, await HelloReposAsync(host));

		await host.RestartAsync();
		string id = OnFolder(host, infra).GetProperty("id").GetString()!;

		Assert.True((await host.DeleteSessionAsync(id, force: false, classify: false)).Ok);
		Assert.DoesNotContain(host.SessionCatalog, session => session.GetProperty("id").GetString() == id);
		Assert.True(Directory.Exists(Path.Combine(infra, ".git")));
	}

	[Fact]
	public async Task TheBranchCheckedOutInAnAddedReposOwnFolderOpensThatFolder() {
		await using var host = await StartWithInfraAsync(_ => { });
		string infra = InfraOf(host.RepoRoot);

		var opened = await host.CreateSessionAsync(new NewSessionRequest { Branch = "main", Repo = infra, Existing = true });
		Assert.True(opened.Ok, opened.Error);
		string id = OnFolder(host, infra).GetProperty("id").GetString()!;

		// Asked for again, by branch or by folder, it is the same session.
		var again = await host.CreateSessionAsync(new NewSessionRequest { Repo = infra, Folder = true });
		Assert.Equal("Loaded the existing session for 'main'.", again.Message);
		Assert.Equal(id, OnFolder(host, infra).GetProperty("id").GetString());
	}

	[Fact]
	public async Task TheHomeFolderIsOpenedAsAFolderWhateverBranchItIsOn() {
		await using var host = await TestHost.StartAsync();
		string homeId = host.WorkspaceSession.SlotId;
		Assert.True((await host.CreateSessionAsync("feature")).Ok);
		host.SelectSession(host.SlotId("feature"));
		Assert.True((await host.DeleteSessionAsync(homeId, force: false, classify: false)).Ok);
		// Its branch is one nobody would think to ask for, and "main" is free for a worktree.
		TempGitRepo.Run(host.RepoRoot, "checkout", "--quiet", "-b", "work");

		var opened = await host.CreateSessionAsync(new NewSessionRequest { Repo = host.RepoRoot, Folder = true });

		Assert.True(opened.Ok, opened.Error);
		var home = OnFolder(host, host.RepoRoot);
		Assert.Equal(homeId, home.GetProperty("id").GetString());
		Assert.Equal("work", home.GetProperty("label").GetString());
	}

	[Fact]
	public async Task OpeningAFolderTakesNoFirstInput() {
		await using var host = await StartWithInfraAsync(_ => { });

		var refused = await host.CreateSessionAsync(
			new NewSessionRequest { Repo = InfraOf(host.RepoRoot), Folder = true, Prompt = "deploy it" });

		Assert.Contains("can't be submitted", refused.Error);
		Assert.Equal([host.RepoRoot], await HelloReposAsync(host));
	}
}
