using Weavie.Core.FileSystem;

namespace Weavie.Core.Tests;

/// <summary><paramref name="inner"/>, except that no save lands. Shared with Weavie.Hosting.Tests.</summary>
internal sealed class AtomicWriteFailureFileSystem(IFileSystem inner) : IFileSystem {
	public bool FileExists(string path) => inner.FileExists(path);
	public bool DirectoryExists(string path) => inner.DirectoryExists(path);
	public bool TryGetStat(string path, out FileStat stat) => inner.TryGetStat(path, out stat);
	public IReadOnlyList<DirectoryEntry> EnumerateDirectory(string path) => inner.EnumerateDirectory(path);
	public string ReadAllText(string path) => inner.ReadAllText(path);
	public bool TryReadAllText(string path, out string contents) => inner.TryReadAllText(path, out contents);
	public byte[] ReadAllBytes(string path) => inner.ReadAllBytes(path);
	public void WriteAllText(string path, string contents) => inner.WriteAllText(path, contents);
	public void WriteAllBytes(string path, byte[] contents) => inner.WriteAllBytes(path, contents);
	public void AppendAllText(string path, string contents) => inner.AppendAllText(path, contents);
	public void WriteAllTextAtomic(string path, string contents) =>
		throw new IOException("Synthetic persistence failure.");
	public IDisposable HoldForWrite(string path) => inner.HoldForWrite(path);
	public void DeleteFile(string path) => inner.DeleteFile(path);
}
