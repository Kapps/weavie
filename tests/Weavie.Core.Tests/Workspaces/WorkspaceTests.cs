using Weavie.Core.Workspaces;
using Xunit;

namespace Weavie.Core.Tests;

/// <summary>What makes two workspaces the same one, and the text that names a workspace.</summary>
public sealed class WorkspaceTests {
	[Theory]
	[InlineData("devbox", "/home/dev/src/game", "git@github.com:example/game.git")]
	[InlineData("dev box/2", @"C:\src\my game", null)]
	public void ARemoteFolderReadsBackFromItsKey(string machine, string folder, string? origin) {
		var workspace = new Workspace.Remote(machine, folder, origin);

		Assert.Equal(workspace, Workspace.Parse(workspace.Key));
	}

	[Fact]
	public void ALocalFolderReadsBackFromItsKey() {
		var workspace = new Workspace.Local(Path.GetTempPath());

		Assert.Equal(workspace, Workspace.Parse(workspace.Key));
	}

	[Theory]
	[InlineData("weavie-remote://devbox")]
	[InlineData("weavie-remote:///%2Fsrc/")]
	public void AKeyNamingNoFolderIsRefused(string key) => Assert.Throws<FormatException>(() => Workspace.Parse(key));

	[Fact]
	public void OneRepoIsOneWorkspaceOnEveryRemoteMachine() {
		var devbox = new Workspace.Remote("devbox", "/src/game", "git@github.com:example/game.git");
		var gpu = new Workspace.Remote("gpu", "/data/game", "https://github.com/example/game");
		var infra = new Workspace.Remote("devbox", "/src/infra", "https://github.com/example/infra");

		Assert.Equal(devbox.Id, gpu.Id);
		Assert.NotEqual(devbox.Id, infra.Id);
	}

	[Fact]
	public void AFolderWithNoOriginIsItsOwnWorkspacePerMachine() {
		var devbox = new Workspace.Remote("devbox", "/src/notes", null);

		Assert.Equal(devbox.Id, new Workspace.Remote("devbox", "/src/notes", null).Id);
		Assert.NotEqual(devbox.Id, new Workspace.Remote("gpu", "/src/notes", null).Id);
		Assert.NotEqual(devbox.Id, new Workspace.Local("/src/notes").Id);
	}

	[Theory]
	[InlineData("/home/dev/src/game", "game")]
	[InlineData(@"C:\src\game\", "game")]
	[InlineData("/", "/")]
	public void ARemoteFolderIsNamedInItsOwnPathStyle(string folder, string label) =>
		Assert.Equal(label, new Workspace.Remote("devbox", folder, null).Label);
}
