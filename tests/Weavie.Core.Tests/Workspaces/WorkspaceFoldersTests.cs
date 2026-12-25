using Weavie.Core.FileSystem;
using Weavie.Core.Git;
using Weavie.Core.Workspaces;
using Weavie.TestSupport;
using Xunit;

namespace Weavie.Core.Tests;

public sealed class WorkspaceFoldersTests : IDisposable {
	private const string Origin = "https://github.com/example/game.git";
	private readonly TempDirectory _root = new("weavie-folders");
	private readonly GitService _git = new();
	private readonly WorkspaceFolders _folders;

	public WorkspaceFoldersTests() {
		_folders = new(new LocalFileSystem(), _git);
	}

	public void Dispose() => _root.Dispose();

	[Fact]
	public async Task AListingMarksReposAndTheOneAskedFor() {
		Repo("game", "git@github.com:example/game.git");
		Repo("infra", "https://github.com/example/infra");
		Repo("scratch", null);
		_root.CreateDirectory("notes");
		_root.CreateDirectory(".cache");

		var listing = await _folders.ListAsync(_root.Path, Origin, CancellationToken.None);

		Assert.Equal(
			[("game", true, true), ("infra", true, false), ("notes", false, false), ("scratch", true, false)],
			listing.Folders.Select(folder => (folder.Name, folder.Repo, folder.Match)));
		Assert.Equal(Path.GetDirectoryName(_root.Path), listing.Parent);
		Assert.Equal((_root.Path, false, false), (listing.Folder.Path, listing.Folder.Repo, listing.Folder.Match));
	}

	[Fact]
	public async Task AListingOfTheRepoItselfSaysSo() {
		string repo = Repo("game", Origin);
		Directory.CreateDirectory(Path.Combine(repo, "src"));

		var listing = await _folders.ListAsync(repo, Origin, CancellationToken.None);

		Assert.Equal(("game", repo, true, true), (listing.Folder.Name, listing.Folder.Path, listing.Folder.Repo, listing.Folder.Match));
		Assert.Equal(["src"], listing.Folders.Select(folder => folder.Name));
	}

	[Fact]
	public async Task TheFirstMatchingFolderWinsAndASubfolderOfTheRepoIsNotIt() {
		string repo = Repo("game", Origin);
		string sub = Directory.CreateDirectory(Path.Combine(repo, "src")).FullName;
		string copy = Repo("game-copy", Origin);

		Assert.Equal(copy, await _folders.FindAsync([sub, copy, repo], Origin, CancellationToken.None));
		Assert.Null(await _folders.FindAsync([sub], Origin, CancellationToken.None));
	}

	[Fact]
	public async Task ACloneLandsInAFolderNamedAfterTheRepoAndAFailureSaysWhatGitSaid() {
		string source = Repo("source.git", null);
		string parent = _root.CreateDirectory("machine");

		string cloned = await GitService.CloneAsync(source, parent, CancellationToken.None);

		Assert.Equal(Path.Combine(parent, "source"), cloned);
		Assert.True(RepoOrigin.Same(source, await _git.GetRemoteUrlAsync(cloned, "origin")));
		var failure = await Assert.ThrowsAsync<GitException>(() => GitService.CloneAsync(source, parent, CancellationToken.None));
		Assert.StartsWith("destination path 'source' already exists", failure.Message, StringComparison.Ordinal);
	}

	private string Repo(string name, string? origin) {
		string path = _root.CreateDirectory(name);
		TempGitRepo.Run(path, "init", "-q");
		if (origin is not null) TempGitRepo.Run(path, "remote", "add", "origin", origin);
		return path;
	}
}
