using System.Security.Cryptography;
using Weavie.Core.FileSystem;
using Weavie.Scripts;

namespace Weavie.Core.Scripts;

/// <summary>Workspace script source, saved once per distinct byte sequence in the session's private archive.</summary>
public sealed class ScriptSourceArchive(string worktree, string folder) : IScriptSourceArchive {
	private HashSet<string> Stored => field ??= LoadStored();

	private HashSet<string> LoadStored() {
		if (!Directory.Exists(folder)) return new(StringComparer.Ordinal);
		SecureFile.CreateDirectory(folder);
		return Directory.EnumerateFiles(folder).Select(path => Path.GetFileName(path)).ToHashSet(StringComparer.Ordinal);
	}

	/// <inheritdoc/>
	public ScriptCapture Capture(string path) {
		try {
			byte[] bytes = WorkspaceRegularFile.ReadAllBytes(worktree, path);
			string version = Convert.ToHexStringLower(SHA256.HashData(bytes));
			string blob = Blob(version);
			if (!File.Exists(blob)) {
				using var stream = new MemoryStream(bytes, writable: false);
				if (!TextFileReader.TryRead(stream, out _)) return new(null, $"'{path}' isn't a text file.");
				SecureFile.CreateDirectory(folder);
				LocalFileSystem.WriteAtomic(blob, temporary => SecureFile.WriteAllBytes(temporary, bytes));
			}
			Stored.Add(version);
			return new(version, null);
		} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) {
			return new(null, ex.Message);
		}
	}

	/// <inheritdoc/>
	public string Read(string version) => File.ReadAllText(Blob(version));

	/// <inheritdoc/>
	public void Retain(IReadOnlySet<string> versions) {
		foreach (string version in Stored.Where(version => !versions.Contains(version)).ToList()) {
			File.Delete(Path.Combine(folder, version));
			Stored.Remove(version);
		}
	}

	private string Blob(string version) => version.Length == 64 && version.All(char.IsAsciiHexDigit)
		? Path.Combine(folder, version)
		: throw new ScriptException("Invalid script source version.");
}
