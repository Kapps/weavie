using Weavie.Core.Scripts;
using Weavie.Scripts;
using Weavie.TestSupport;
using Xunit;

namespace Weavie.Core.Tests.Scripts;

public sealed class DiskScriptLibraryFilesTests : IDisposable {
	private readonly TempDirectory _dir = new();

	public void Dispose() => _dir.Dispose();

	private static IReadOnlyList<ScriptLibraryItem> List(string folder) =>
		[.. DiskScriptLibraryFiles.Instance.List(folder).OrderBy(item => item.Name, StringComparer.Ordinal)];

	[Fact]
	public void AMissingFolderListsNothing() => Assert.Empty(List(_dir.Combine("absent")));

	[Fact]
	public void ListsFilesWithTheirSizeAndFolders() {
		_dir.WriteFile("lib/watch/SCRIPT.md", "12345");
		_dir.CreateDirectory("lib", "watch", "sub");

		Assert.Equal(
			[new("SCRIPT.md", ScriptLibraryItemKind.File, 5), new("sub", ScriptLibraryItemKind.Folder, 0)],
			List(_dir.Combine("lib", "watch")));
	}

	[Fact]
	public void ReportsLinksToFilesAndFoldersWithoutFollowingThem() {
		string target = _dir.CreateDirectory("elsewhere");
		_dir.WriteFile("elsewhere/big.bin", new string('x', 1000));
		string lib = _dir.CreateDirectory("lib");
		Directory.CreateSymbolicLink(Path.Combine(lib, "folder-link"), target);
		File.CreateSymbolicLink(Path.Combine(lib, "file-link"), Path.Combine(target, "big.bin"));

		Assert.Equal(
			[new("file-link", ScriptLibraryItemKind.Link, 0), new("folder-link", ScriptLibraryItemKind.Link, 0)],
			List(lib));
	}

	[Fact]
	public void TheLibraryReadsARealEntryAndRefusesALinkInside() {
		string personal = _dir.CreateDirectory("personal");
		_dir.WriteFile("personal/watch/SCRIPT.md", "---\ndescription: d\nrun: r\ninterval: once\ntimeLimitSeconds: 5\n---\n");
		_dir.WriteFile("personal/watch/watch.py", "print()");
		var library = new ScriptLibrary(DiskScriptLibraryFiles.Instance, personal, WeaviePaths.RepositoryScriptsDir(_dir.Combine("worktree")));
		Assert.Equal(["SCRIPT.md", "watch.py"], Assert.IsType<ScriptLibraryEntry.Valid>(Assert.Single(library.List())).Files);

		File.CreateSymbolicLink(Path.Combine(personal, "watch", "shared.py"), Path.Combine(personal, "watch", "watch.py"));

		Assert.Equal("'shared.py' is a symbolic link; links are never followed.", Assert.IsType<ScriptLibraryEntry.Invalid>(Assert.Single(library.List())).Error);
	}

	[Fact]
	public void CopiesAFileIntoNewFolders_AndDeletesAFolderWithEverythingInIt() {
		string source = _dir.WriteFile("lib/watch/watch.py", "print()");
		string copy = _dir.Combine("copies", "abc");

		DiskScriptLibraryFiles.Instance.CopyFile(source, Path.Combine(copy, "nested", "watch.py"));
		Assert.Equal("print()", File.ReadAllText(Path.Combine(copy, "nested", "watch.py")));

		DiskScriptLibraryFiles.Instance.DeleteFolder(copy);
		Assert.False(Directory.Exists(copy));
		DiskScriptLibraryFiles.Instance.DeleteFolder(copy);
	}
}
