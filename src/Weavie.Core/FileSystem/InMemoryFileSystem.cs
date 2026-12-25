using System.Collections.Concurrent;
using System.Text;

namespace Weavie.Core.FileSystem;

/// <summary>
/// In-memory filesystem test fake. Paths are normalized to full form so relative and absolute spellings of
/// the same file collide as expected.
/// </summary>
public sealed class InMemoryFileSystem : IFileSystem {
	private readonly ConcurrentDictionary<string, byte[]> _files;
	private readonly StringComparison _comparison;
	// Logical mtimes: a monotonic write counter (not wall-clock), bumped per write so TryGetStat's mtime
	// changes on every content change — the etag contract the file:// provider needs.
	private readonly ConcurrentDictionary<string, long> _mtimes;
	private long _clock;

	/// <summary>Creates an empty in-memory filesystem.</summary>
	public InMemoryFileSystem() : this(StringComparison.Ordinal) {
	}

	/// <summary>Creates a filesystem whose lookups use the supplied name comparison.</summary>
	public InMemoryFileSystem(StringComparison comparison) {
		_comparison = comparison;
		var comparer = StringComparer.FromComparison(comparison);
		_files = new(comparer);
		_mtimes = new(comparer);
	}

	/// <summary>Creates an in-memory filesystem pre-populated from <paramref name="seed"/> (path -&gt; contents).</summary>
	public InMemoryFileSystem(IEnumerable<KeyValuePair<string, string>> seed) : this() {
		ArgumentNullException.ThrowIfNull(seed);
		foreach (var (path, contents) in seed) {
			string normalized = Normalize(path);
			_files[normalized] = Encoding.UTF8.GetBytes(contents);
			_mtimes[normalized] = Interlocked.Increment(ref _clock);
		}
	}

	/// <inheritdoc/>
	public bool FileExists(string path) => _files.ContainsKey(Normalize(path));

	/// <inheritdoc/>
	public bool DirectoryExists(string path) {
		string prefix = WithTrailingSeparator(Normalize(path));
		return _files.Keys.Any(key => key.StartsWith(prefix, _comparison));
	}

	/// <inheritdoc/>
	public bool TryGetStat(string path, out FileStat stat) {
		string normalized = Normalize(path);
		if (_files.TryGetValue(normalized, out byte[]? contents)) {
			long mtime = _mtimes.TryGetValue(normalized, out long m) ? m : 0;
			stat = new FileStat(true, false, mtime, mtime, contents.Length);
			return true;
		}

		if (DirectoryExists(path)) {
			stat = new FileStat(true, true, 0, 0, 0);
			return true;
		}

		stat = default;
		return false;
	}

	/// <inheritdoc/>
	public IReadOnlyList<DirectoryEntry> EnumerateDirectory(string path) {
		string prefix = WithTrailingSeparator(Normalize(path));
		var subdirs = new HashSet<string>(_files.Comparer);
		var files = new HashSet<string>(_files.Comparer);
		foreach (string key in _files.Keys) {
			if (!key.StartsWith(prefix, _comparison)) {
				continue;
			}

			string rest = key[prefix.Length..];
			int separator = rest.IndexOf(Path.DirectorySeparatorChar);
			if (separator < 0) {
				files.Add(rest);
			} else {
				subdirs.Add(rest[..separator]);
			}
		}

		var entries = new List<DirectoryEntry>(subdirs.Count + files.Count);
		entries.AddRange(subdirs.Select(name => new DirectoryEntry(name, true)));
		entries.AddRange(files.Where(name => !subdirs.Contains(name)).Select(name => new DirectoryEntry(name, false)));
		return entries;
	}

	private static string WithTrailingSeparator(string path) =>
		path.EndsWith(Path.DirectorySeparatorChar) ? path : path + Path.DirectorySeparatorChar;

	/// <inheritdoc/>
	public string ReadAllText(string path) {
		if (_files.TryGetValue(Normalize(path), out byte[]? contents)) {
			return Encoding.UTF8.GetString(contents);
		}

		throw new FileNotFoundException($"No in-memory file at '{path}'.", path);
	}

	/// <inheritdoc/>
	public bool TryReadAllText(string path, out string contents) {
		if (_files.TryGetValue(Normalize(path), out byte[]? bytes)) {
			using var stream = new MemoryStream(bytes, writable: false);
			return TextFileReader.TryRead(stream, out contents);
		}

		throw new FileNotFoundException($"No in-memory file at '{path}'.", path);
	}

	/// <inheritdoc/>
	public byte[] ReadAllBytes(string path) {
		if (_files.TryGetValue(Normalize(path), out byte[]? contents)) {
			return (byte[])contents.Clone();
		}

		throw new FileNotFoundException($"No in-memory file at '{path}'.", path);
	}

	/// <inheritdoc/>
	public void WriteAllText(string path, string contents) {
		ArgumentNullException.ThrowIfNull(contents);
		Store(path, Encoding.UTF8.GetBytes(contents));
	}

	/// <inheritdoc/>
	public void WriteAllBytes(string path, byte[] contents) {
		ArgumentNullException.ThrowIfNull(contents);
		Store(path, (byte[])contents.Clone());
	}

	/// <inheritdoc/>
	public void AppendAllText(string path, string contents) {
		ArgumentNullException.ThrowIfNull(contents);
		byte[] added = Encoding.UTF8.GetBytes(contents);
		byte[] existing = _files.TryGetValue(Normalize(path), out byte[]? current) ? current : [];
		Store(path, [.. existing, .. added]);
	}

	/// <inheritdoc/>
	public void WriteAllTextAtomic(string path, string contents) {
		// A single dictionary assignment is atomic, honoring the same all-or-nothing contract
		// the real filesystem provides via temp-file + replace.
		ArgumentNullException.ThrowIfNull(contents);
		Store(path, Encoding.UTF8.GetBytes(contents));
	}

	private void Store(string path, byte[] contents) {
		string normalized = Normalize(path);
		_files[normalized] = contents;
		_mtimes[normalized] = Interlocked.Increment(ref _clock);
	}

	/// <inheritdoc/>
	public IDisposable HoldForWrite(string path) => new MemoryStream(0);

	/// <inheritdoc/>
	public void DeleteFile(string path) {
		string normalized = Normalize(path);
		_files.TryRemove(normalized, out _);
		_mtimes.TryRemove(normalized, out _);
	}

	/// <summary>All file paths currently present (normalized), for test assertions.</summary>
	public IReadOnlyCollection<string> Paths => _files.Keys.ToArray();

	private static string Normalize(string path) {
		ArgumentException.ThrowIfNullOrEmpty(path);
		return Path.GetFullPath(path);
	}
}
