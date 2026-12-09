using Weavie.Core.FileSystem;
using Weavie.Scripts;

namespace Weavie.Core.Scripts;

/// <summary>Workspace script source, saved once per text revision in the session's private archive.</summary>
public sealed class ScriptSourceArchive(IFileSystem files, string worktree, string folder) : IScriptSourceArchive {
	private HashSet<string> Stored => field ??= files.EnumerateDirectory(folder)
		.Where(entry => !entry.IsDirectory).Select(entry => entry.Name).ToHashSet(StringComparer.Ordinal);

	/// <inheritdoc/>
	public ScriptCapture Capture(string path) {
		try {
			if (WorktreeTextFile.TryRead(files, worktree, path, null, out var file) is { } error) return new(null, error);
			string version = file.Hash;
			string blob = Blob(version);
			if (!files.FileExists(blob)) files.WriteAllTextAtomic(blob, file.Text);
			Stored.Add(version);
			return new(version, null);
		} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) {
			return new(null, ex.Message);
		}
	}

	/// <inheritdoc/>
	public string Read(string version) => files.ReadAllText(Blob(version));

	/// <inheritdoc/>
	public void Retain(IReadOnlySet<string> versions) {
		foreach (string version in Stored.Where(version => !versions.Contains(version)).ToList()) {
			files.DeleteFile(Path.Combine(folder, version));
			Stored.Remove(version);
		}
	}

	private string Blob(string version) => version.Length == 64 && version.All(char.IsAsciiHexDigit)
		? Path.Combine(folder, version)
		: throw new ScriptException("Invalid script source version.");
}
