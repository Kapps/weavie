using System.Globalization;
using System.Text.RegularExpressions;

namespace Weavie.Scripts;

/// <summary>Which library folder an entry is in; a later scope shadows an earlier one of the same name.</summary>
public enum ScriptScope {
	/// <summary>The user's own folder, seen from every repository.</summary>
	Personal,

	/// <summary>The repository's folder in the session's worktree.</summary>
	Repository,
}

/// <summary>What a library folder holds at one name.</summary>
public enum ScriptLibraryItemKind {
	/// <summary>A regular file.</summary>
	File,

	/// <summary>A folder.</summary>
	Folder,

	/// <summary>A symbolic link, never followed.</summary>
	Link,
}

/// <summary>One item directly inside a folder.</summary>
/// <param name="Name">Its leaf name.</param>
/// <param name="Kind">What it is, without following a link.</param>
/// <param name="Size">Its size in bytes when it is a file.</param>
public readonly record struct ScriptLibraryItem(string Name, ScriptLibraryItemKind Kind, long Size);

/// <summary>The library's view of the disk.</summary>
public interface IScriptLibraryFiles {
	/// <summary>The items directly inside <paramref name="folder"/>; empty when it does not exist.</summary>
	IReadOnlyList<ScriptLibraryItem> List(string folder);

	/// <summary>The UTF-8 text of the file at <paramref name="path"/>.</summary>
	string ReadText(string path);

	/// <summary>Copies the file at <paramref name="source"/> to <paramref name="destination"/>, creating its folders.</summary>
	void CopyFile(string source, string destination);

	/// <summary>Whether <paramref name="folder"/> exists.</summary>
	bool FolderExists(string folder);

	/// <summary>Deletes <paramref name="folder"/> and everything in it; a missing folder is no error.</summary>
	void DeleteFolder(string folder);
}

/// <summary>One entry of the library: <see cref="Valid"/> with its header and files, or <see cref="Invalid"/> with its error.</summary>
/// <param name="Name">The folder's name.</param>
/// <param name="Scope">The library folder it is in.</param>
/// <param name="Path">The entry's folder.</param>
public abstract record ScriptLibraryEntry(string Name, ScriptScope Scope, string Path) {
	/// <summary>The scope of the entry of the same name that wins over it, when one does.</summary>
	public ScriptScope? ShadowedBy { get; init; }

	/// <summary>An entry that can be armed.</summary>
	/// <param name="Name">The folder's name.</param>
	/// <param name="Scope">The library folder it is in.</param>
	/// <param name="Path">The entry's folder.</param>
	/// <param name="Header">Its <c>SCRIPT.md</c> frontmatter.</param>
	/// <param name="Files">Its files relative to <paramref name="Path"/>, '/'-separated and sorted.</param>
	public sealed record Valid(string Name, ScriptScope Scope, string Path, ScriptHeader Header, IReadOnlyList<string> Files)
		: ScriptLibraryEntry(Name, Scope, Path);

	/// <summary>An entry that breaks a rule, and is refused at arm.</summary>
	/// <param name="Name">The folder's name.</param>
	/// <param name="Scope">The library folder it is in.</param>
	/// <param name="Path">The entry's folder.</param>
	/// <param name="Error">Why it is invalid, in one sentence.</param>
	/// <param name="HeaderPath">Its <c>SCRIPT.md</c>, when that file exists.</param>
	public sealed record Invalid(string Name, ScriptScope Scope, string Path, string Error, string? HeaderPath)
		: ScriptLibraryEntry(Name, Scope, Path);
}

/// <summary>A scope's name as Weavie writes it to agents and the page.</summary>
public static class ScriptScopeNames {
	/// <summary><c>personal</c> or <c>repository</c>.</summary>
	public static string Name(this ScriptScope scope) => scope == ScriptScope.Personal ? "personal" : "repository";
}

/// <summary>
/// The script library over a personal and a repository folder, read at each call. See
/// docs/specs/armed-script-library/requirements.md.
/// </summary>
public sealed partial class ScriptLibrary(IScriptLibraryFiles files, string personalFolder, string repositoryFolder) {
	/// <summary>The file holding an entry's header.</summary>
	public const string HeaderFile = "SCRIPT.md";

	/// <summary>The most files an entry may hold.</summary>
	public const int MaxFiles = 64;

	/// <summary>The most bytes an entry's files may total.</summary>
	public const long MaxBytes = 256 * 1024;

	/// <summary>The disk the library reads, and copies entries through.</summary>
	public IScriptLibraryFiles Files => files;

	/// <summary>The personal library folder.</summary>
	public string PersonalFolder => personalFolder;

	/// <summary>The repository library folder.</summary>
	public string RepositoryFolder => repositoryFolder;

	/// <summary>The valid entries of <paramref name="entries"/> that no other entry shadows: those an arm by name reaches.</summary>
	public static IEnumerable<ScriptLibraryEntry.Valid> Armable(IEnumerable<ScriptLibraryEntry> entries) =>
		entries.OfType<ScriptLibraryEntry.Valid>().Where(entry => entry.ShadowedBy is null);

	/// <summary>
	/// Every entry in both folders, by name and then the winning scope first; throws <see cref="ScriptException"/> naming
	/// a library folder that exists but can't be read.
	/// </summary>
	public IReadOnlyList<ScriptLibraryEntry> List() =>
		[.. Folder(personalFolder, ScriptScope.Personal)
			.Concat(Folder(repositoryFolder, ScriptScope.Repository))
			.GroupBy(entry => entry.Name, StringComparer.Ordinal)
			.OrderBy(group => group.Key, StringComparer.Ordinal)
			.SelectMany(group => {
				var ordered = group.OrderByDescending(entry => entry.Scope).ToList();
				return ordered.Select((entry, i) => i == 0 ? entry : entry with { ShadowedBy = ordered[0].Scope });
			})];

	private IEnumerable<ScriptLibraryEntry> Folder(string folder, ScriptScope scope) {
		IReadOnlyList<ScriptLibraryItem> items;
		try {
			items = files.List(folder);
		} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
			throw new ScriptException($"The {scope.Name()} script library folder {folder} couldn't be read: {ex.Message}");
		}
		return items
			.Where(item => item.Kind != ScriptLibraryItemKind.File)
			.Select(item => Entry(item, System.IO.Path.Combine(folder, item.Name), scope));
	}

	private ScriptLibraryEntry Entry(ScriptLibraryItem item, string path, ScriptScope scope) {
		try {
			if (!EntryName().IsMatch(item.Name)) {
				throw new ScriptException("The folder name must be 1 to 64 of a-z, 0-9 and '-', starting with a letter or digit.");
			}
			if (item.Kind == ScriptLibraryItemKind.Link) throw new ScriptException("The entry is a symbolic link; links are never followed.");
			var walked = new List<string>();
			Walk(path, "", walked, 0);
			if (!walked.Contains(HeaderFile)) throw new ScriptException($"The entry has no {HeaderFile}.");
			var header = ScriptHeader.Read(files.ReadText(System.IO.Path.Combine(path, HeaderFile)));
			return new ScriptLibraryEntry.Valid(item.Name, scope, path, header, [.. walked.Order(StringComparer.Ordinal)]);
		} catch (Exception ex) when (ex is ScriptException or IOException or UnauthorizedAccessException) {
			return new ScriptLibraryEntry.Invalid(item.Name, scope, path, ex.Message, HeaderPathIn(item, path));
		}
	}

	// The entry's SCRIPT.md when it is a regular file directly in a real folder; a folder that can't be listed has none.
	private string? HeaderPathIn(ScriptLibraryItem item, string path) {
		if (item.Kind != ScriptLibraryItemKind.Folder) return null;
		try {
			return files.List(path).Any(file => file.Name == HeaderFile && file.Kind == ScriptLibraryItemKind.File)
				? System.IO.Path.Combine(path, HeaderFile)
				: null;
		} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
			return null;
		}
	}

	// Adds each file under folder to walked, refusing a link and stopping at the first file or byte past the bounds.
	private long Walk(string folder, string prefix, List<string> walked, long bytes) {
		foreach (var item in files.List(folder)) {
			string relative = prefix + item.Name;
			switch (item.Kind) {
				case ScriptLibraryItemKind.Link:
					throw new ScriptException($"'{relative}' is a symbolic link; links are never followed.");
				case ScriptLibraryItemKind.Folder:
					bytes = Walk(System.IO.Path.Combine(folder, item.Name), relative + "/", walked, bytes);
					break;
				default:
					walked.Add(relative);
					bytes += item.Size;
					if (walked.Count > MaxFiles) throw new ScriptException($"The entry holds more than {MaxFiles} files; the limit is {MaxFiles}.");
					if (bytes > MaxBytes) throw new ScriptException(string.Create(
						CultureInfo.InvariantCulture, $"The entry's files total more than {MaxBytes:N0} bytes; the limit is {MaxBytes:N0}."));
					break;
			}
		}
		return bytes;
	}

	[GeneratedRegex("^[a-z0-9][a-z0-9-]{0,63}$")]
	private static partial Regex EntryName();
}
