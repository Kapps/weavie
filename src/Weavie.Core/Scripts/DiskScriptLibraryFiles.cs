using Weavie.Scripts;

namespace Weavie.Core.Scripts;

/// <summary>The script library's folders on disk; a symbolic link or junction is reported as a link and never followed.</summary>
public sealed class DiskScriptLibraryFiles : IScriptLibraryFiles {
	/// <summary>The one instance; it holds no state.</summary>
	public static DiskScriptLibraryFiles Instance { get; } = new();

	private DiskScriptLibraryFiles() {
	}

	/// <inheritdoc/>
	public IReadOnlyList<ScriptLibraryItem> List(string folder) {
		var directory = new DirectoryInfo(folder);
		if (!directory.Exists) return [];
		return [.. directory.EnumerateFileSystemInfos().Select(info => info switch {
			_ when info.LinkTarget is not null => new ScriptLibraryItem(info.Name, ScriptLibraryItemKind.Link, 0),
			FileInfo file => new ScriptLibraryItem(info.Name, ScriptLibraryItemKind.File, file.Length),
			_ => new ScriptLibraryItem(info.Name, ScriptLibraryItemKind.Folder, 0),
		})];
	}

	/// <inheritdoc/>
	public string ReadText(string path) => File.ReadAllText(path);

	/// <inheritdoc/>
	public void CopyFile(string source, string destination) {
		Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
		File.Copy(source, destination, overwrite: false);
	}

	/// <inheritdoc/>
	public bool FolderExists(string folder) => Directory.Exists(folder);

	/// <inheritdoc/>
	public void DeleteFolder(string folder) {
		if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
	}
}
