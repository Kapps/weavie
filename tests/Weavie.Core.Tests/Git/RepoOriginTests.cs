using Weavie.Core.Git;
using Xunit;

namespace Weavie.Core.Tests;

public sealed class RepoOriginTests {
	[Theory]
	[InlineData("https://github.com/Kapps/weavie.git", "git@github.com:Kapps/weavie.git")]
	[InlineData("https://github.com/Kapps/weavie", "ssh://git@github.com/Kapps/weavie.git/")]
	[InlineData("https://user:secret@github.com/kapps/Weavie.git", "https://github.com/Kapps/weavie")]
	[InlineData("ssh://git@git.example.com:2222/team/weavie.git", "https://git.example.com:8443/team/weavie")]
	[InlineData("ssh://git@[::1]:2222/weavie", "https://[::1]/weavie")]
	[InlineData("/srv/git/weavie.git", "/srv/git/weavie")]
	public void OneRepoIsTheSameOverEveryProtocol(string a, string b) => Assert.True(RepoOrigin.Same(a, b));

	[Theory]
	[InlineData("https://github.com/Kapps/weavie", "https://github.com/Kapps/infra")]
	[InlineData("https://github.com/Kapps/weavie", "https://gitlab.com/Kapps/weavie")]
	[InlineData("https://gitlab.com/one/team/app", "https://gitlab.com/two/team/app")]
	[InlineData(null, null)]
	[InlineData("", "")]
	public void DifferentReposAndMissingOriginsAreNotTheSame(string? a, string? b) => Assert.False(RepoOrigin.Same(a, b));

	[Theory]
	[InlineData("git@github.com:Kapps/weavie.git", "weavie")]
	[InlineData("https://github.com/example/MyGame", "MyGame")]
	[InlineData(@"C:\git\weavie.git", "weavie")]
	public void ACloneIsNamedAfterItsRepo(string origin, string folder) => Assert.Equal(folder, RepoOrigin.FolderName(origin));

	[Theory]
	[InlineData("https://user:secret@github.com/Kapps/weavie.git", "https://github.com/Kapps/weavie.git")]
	[InlineData("https://token@github.com/Kapps/weavie", "https://github.com/Kapps/weavie")]
	[InlineData("https://token@git.example.com:8443/team/weavie", "https://git.example.com:8443/team/weavie")]
	[InlineData("git@github.com:Kapps/weavie.git", "git@github.com:Kapps/weavie.git")]
	public void ASecretInTheOriginNeverLeavesTheMachine(string origin, string sent) =>
		Assert.Equal(sent, RepoOrigin.WithoutCredentials(origin));
}
