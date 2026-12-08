using System.Globalization;
using Xunit;

namespace Weavie.Scripts.Tests;

public sealed class ScriptLibraryTests {
	private const string Personal = "/home/me/.weavie/scripts";
	private const string Repository = "/work/tree/.weavie/scripts";

	private const string Header = "---\ndescription: Watch a PR.\nrun: python3 watch.py\ninterval: 60\ntimeLimitSeconds: 30\n---\nnotes";

	private readonly FakeLibraryFiles _files = new();

	private IReadOnlyList<ScriptLibraryEntry> List() => new ScriptLibrary(_files, Personal, Repository).List();

	private static ScriptLibraryEntry Only(IReadOnlyList<ScriptLibraryEntry> entries) => Assert.Single(entries);

	private static string ErrorOf(ScriptLibraryEntry entry) => Assert.IsType<ScriptLibraryEntry.Invalid>(entry).Error;

	[Fact]
	public void AValidEntryCarriesItsHeaderAndSortedFiles() {
		_files.Add($"{Personal}/watch-pr/SCRIPT.md", Header);
		_files.Add($"{Personal}/watch-pr/watch.py", "print()");
		_files.Add($"{Personal}/watch-pr/lib/gh.py", "x");

		var entry = Assert.IsType<ScriptLibraryEntry.Valid>(Only(List()));

		Assert.Equal(("watch-pr", ScriptScope.Personal, Path.Combine(Personal, "watch-pr")), (entry.Name, entry.Scope, entry.Path));
		Assert.Equal("python3 watch.py", entry.Header.Run);
		Assert.Equal(["SCRIPT.md", "lib/gh.py", "watch.py"], entry.Files);
		Assert.Null(entry.ShadowedBy);
	}

	[Fact]
	public void MissingFoldersAreAnEmptyLibrary() => Assert.Empty(List());

	[Fact]
	public void FilesBesideEntriesAreNotEntries() {
		_files.Add($"{Repository}/README.md", "about");

		Assert.Empty(List());
	}

	[Fact]
	public void TheRepositoryShadowsThePersonalEntryOfTheSameName_EvenWhenInvalid() {
		_files.Add($"{Personal}/watch-pr/SCRIPT.md", Header);
		_files.Add($"{Repository}/watch-pr/SCRIPT.md", "broken");

		var entries = List();

		Assert.Equal(
			[(ScriptScope.Repository, (ScriptScope?)null), (ScriptScope.Personal, ScriptScope.Repository)],
			entries.Select(entry => (entry.Scope, entry.ShadowedBy)));
		Assert.IsType<ScriptLibraryEntry.Invalid>(entries[0]);
	}

	[Fact]
	public void EntriesAreOrderedByName() {
		foreach (string name in new[] { "zeta", "alpha", "mid" }) _files.Add($"{Repository}/{name}/SCRIPT.md", Header);
		_files.Add($"{Personal}/beta/SCRIPT.md", Header);

		Assert.Equal(["alpha", "beta", "mid", "zeta"], List().Select(entry => entry.Name));
	}

	[Theory]
	[InlineData("Watch")]
	[InlineData("-watch")]
	[InlineData("watch_pr")]
	[InlineData("a-name-that-is-sixty-five-characters-long-which-is-one-past-the-max")]
	public void RefusesABadFolderName(string name) {
		_files.Add($"{Personal}/{name}/SCRIPT.md", Header);

		Assert.Equal("The folder name must be 1 to 64 of a-z, 0-9 and '-', starting with a letter or digit.", ErrorOf(Only(List())));
	}

	[Fact]
	public void AcceptsASixtyFourCharacterName() {
		string name = new('a', 64);
		_files.Add($"{Personal}/{name}/SCRIPT.md", Header);

		Assert.IsType<ScriptLibraryEntry.Valid>(Only(List()));
	}

	[Fact]
	public void RefusesAnEntryWithoutAHeaderFile() {
		_files.Add($"{Personal}/watch/script.md", Header);

		Assert.Equal("The entry has no SCRIPT.md.", ErrorOf(Only(List())));
	}

	[Fact]
	public void AnInvalidHeaderIsTheEntrysError() {
		_files.Add($"{Personal}/watch/SCRIPT.md", "---\nrun: r\n---");

		var entry = Assert.IsType<ScriptLibraryEntry.Invalid>(Only(List()));

		Assert.Equal("SCRIPT.md needs 'description'.", entry.Error);
		Assert.Equal(Path.Combine(Personal, "watch", "SCRIPT.md"), entry.HeaderPath);
	}

	[Fact]
	public void RefusesALinkedEntryFolder() {
		_files.Link($"{Personal}/watch");

		Assert.Equal("The entry is a symbolic link; links are never followed.", ErrorOf(Only(List())));
	}

	[Fact]
	public void RefusesALinkInsideAnEntry() {
		_files.Add($"{Personal}/watch/SCRIPT.md", Header);
		_files.Link($"{Personal}/watch/lib/shared");

		Assert.Equal("'lib/shared' is a symbolic link; links are never followed.", ErrorOf(Only(List())));
	}

	[Fact]
	public void TheFileLimitCountsSubfolders() {
		_files.Add($"{Personal}/watch/SCRIPT.md", Header);
		for (int i = 1; i < ScriptLibrary.MaxFiles; i++) _files.Add($"{Personal}/watch/sub/{i}.py", "");
		Assert.IsType<ScriptLibraryEntry.Valid>(Only(List()));

		_files.Add($"{Personal}/watch/sub/deeper/extra.py", "");
		Assert.Equal("The entry holds more than 64 files; the limit is 64.", ErrorOf(Only(List())));
	}

	[Fact]
	public void TheSizeLimitTotalsEveryFile() {
		_files.Add($"{Personal}/watch/SCRIPT.md", Header);
		_files.Add($"{Personal}/watch/a.bin", new string('a', (int)ScriptLibrary.MaxBytes - Header.Length));
		Assert.IsType<ScriptLibraryEntry.Valid>(Only(List()));

		_files.Add($"{Personal}/watch/sub/b.bin", "b");
		Assert.Equal("The entry's files total more than 262,144 bytes; the limit is 262,144.", ErrorOf(Only(List())));
	}

	[Fact]
	public void AnUnreadableEntryIsInvalidWithTheReason() {
		_files.Add($"{Personal}/watch/SCRIPT.md", Header);
		_files.Unreadable = $"{Personal}/watch/SCRIPT.md";

		Assert.Equal("Access denied.", ErrorOf(Only(List())));
	}

	[Fact]
	public void AnEntryWithoutAHeaderFileHasNoHeaderPath() {
		_files.Add($"{Personal}/watch/notes.txt", "x");

		Assert.Null(Assert.IsType<ScriptLibraryEntry.Invalid>(Only(List())).HeaderPath);
	}

	[Fact]
	public void AnUnreadableLibraryFolderIsRefusedNamingIt() {
		_files.UnreadableFolder = Personal;

		var refused = Assert.Throws<ScriptException>(List);

		Assert.Equal($"The personal script library folder {Personal} couldn't be read: Access denied.", refused.Message);
	}

	[Fact]
	public void TheSizeErrorIgnoresTheMachinesCulture() {
		var culture = CultureInfo.CurrentCulture;
		CultureInfo.CurrentCulture = new CultureInfo("de-DE");
		try {
			_files.Add($"{Personal}/watch/SCRIPT.md", Header);
			_files.Add($"{Personal}/watch/a.bin", new string('a', (int)ScriptLibrary.MaxBytes));

			Assert.Equal("The entry's files total more than 262,144 bytes; the limit is 262,144.", ErrorOf(Only(List())));
		} finally {
			CultureInfo.CurrentCulture = culture;
		}
	}

	[Fact]
	public void ArmableKeepsOnlyValidWinners() {
		_files.Add($"{Personal}/watch-pr/SCRIPT.md", Header);
		_files.Add($"{Repository}/watch-pr/SCRIPT.md", Header);
		_files.Add($"{Repository}/broken/SCRIPT.md", "no header");

		var armable = Assert.Single(ScriptLibrary.Armable(List()));

		Assert.Equal(("watch-pr", ScriptScope.Repository), (armable.Name, armable.Scope));
	}

	[Fact]
	public void EachListReadsTheFoldersAgain() {
		var library = new ScriptLibrary(_files, Personal, Repository);
		Assert.Empty(library.List());

		_files.Add($"{Repository}/watch/SCRIPT.md", Header);

		Assert.Equal("watch", Assert.Single(library.List()).Name);
	}
}

/// <summary>Files and links in memory, keyed by '/'-separated absolute path; a Windows separator reads as '/'.</summary>
internal sealed class FakeLibraryFiles : IScriptLibraryFiles {
	private readonly Dictionary<string, string> _texts = new(StringComparer.Ordinal);
	private readonly HashSet<string> _links = new(StringComparer.Ordinal);

	public string? Unreadable { get; set; }

	public string? UnreadableFolder { get; set; }

	public void Add(string path, string text) => _texts[path] = text;

	public void Link(string path) => _links.Add(path);

	public IReadOnlyList<ScriptLibraryItem> List(string folder) {
		if (Slashed(folder) == UnreadableFolder) throw new UnauthorizedAccessException("Access denied.");
		string prefix = Slashed(folder).TrimEnd('/') + "/";
		var items = new Dictionary<string, ScriptLibraryItem>(StringComparer.Ordinal);
		foreach (string path in _texts.Keys.Concat(_links).Where(path => path.StartsWith(prefix, StringComparison.Ordinal))) {
			string rest = path[prefix.Length..];
			int slash = rest.IndexOf('/', StringComparison.Ordinal);
			string name = slash < 0 ? rest : rest[..slash];
			items[name] = slash >= 0 ? new(name, ScriptLibraryItemKind.Folder, 0)
				: _links.Contains(path) ? new(name, ScriptLibraryItemKind.Link, 0)
				: new(name, ScriptLibraryItemKind.File, _texts[path].Length);
		}
		return [.. items.Values];
	}

	public IReadOnlyCollection<string> Paths => _texts.Keys;

	public string? FailCopy { get; set; }

	public void CopyFile(string source, string destination) {
		if (Slashed(source) == FailCopy) throw new IOException("Disk full.");
		_texts[Slashed(destination)] = _texts[Slashed(source)];
	}

	public bool FolderExists(string folder) {
		string prefix = Slashed(folder).TrimEnd('/') + "/";
		return _texts.Keys.Any(path => path.StartsWith(prefix, StringComparison.Ordinal));
	}

	public string? FailDelete { get; set; }

	public void DeleteFolder(string folder) {
		if (Slashed(folder) == FailDelete) throw new IOException("In use.");
		string prefix = Slashed(folder).TrimEnd('/') + "/";
		foreach (string path in _texts.Keys.Where(path => path.StartsWith(prefix, StringComparison.Ordinal)).ToList()) _texts.Remove(path);
	}

	public string ReadText(string path) => (path = Slashed(path)) == Unreadable ? throw new UnauthorizedAccessException("Access denied.") : _texts[path];

	private static string Slashed(string path) => path.Replace('\\', '/');
}
