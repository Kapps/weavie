using System.Formats.Tar;
using System.IO.Compression;
using System.Text;

namespace Weavie.Hosting.Desktop;

internal static class DesktopArchivePaths {
	internal static bool IsComponent(string part) {
		if (part.Length == 0 || part.EndsWith('.') || part.EndsWith(' ')
			|| part.Any(character => char.IsControl(character) || "<>:\"/\\|?*".Contains(character))) {
			return false;
		}
		string device = part.Split('.', 2)[0].TrimEnd(' ').ToUpperInvariant();
		return device is not ("CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$")
			&& !(device.Length == 4 && (device.StartsWith("COM", StringComparison.Ordinal) || device.StartsWith("LPT", StringComparison.Ordinal))
				&& "123456789¹²³".Contains(device[3]));
	}
}

internal sealed class DesktopReplacementArchive(string staging, DesktopInstallLayout layout, Func<long> availableBytes) {
	private const string MacMetadata = "__MACOSX";
	private readonly string _stagingRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(staging)) + Path.DirectorySeparatorChar;
	private readonly Dictionary<string, Node> _entries = new(StringComparer.OrdinalIgnoreCase);
	private readonly byte[] _buffer = new byte[65536];

	internal async Task<string> ExtractAsync(Stream archive, CancellationToken ct) {
		if (layout.Platform == "linux-x64") {
			using var gzip = new GZipStream(archive, CompressionMode.Decompress, leaveOpen: true);
			using var tar = new TarReader(gzip);
			while (await tar.GetNextEntryAsync(cancellationToken: ct).ConfigureAwait(false) is { } entry) {
				bool directory = entry.EntryType switch {
					TarEntryType.Directory => true,
					TarEntryType.RegularFile or TarEntryType.V7RegularFile => false,
					_ => throw new InvalidDataException($"Unsupported tar entry type for '{entry.Name}'."),
				};
				await WriteAsync(entry.Name, directory, (int)entry.Mode, entry.Length, entry.DataStream, ct).ConfigureAwait(false);
			}
		} else {
			using var zip = new ZipArchive(archive, ZipArchiveMode.Read, leaveOpen: true);
			foreach (var entry in zip.Entries) {
				ct.ThrowIfCancellationRequested();
				int mode = (int)((uint)entry.ExternalAttributes >> 16);
				bool directory = entry.FullName.EndsWith('/') || (entry.ExternalAttributes & (int)FileAttributes.Directory) != 0;
				int type = mode & 0xF000;
				if ((entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0
					|| (type != 0 && type != (directory ? 0x4000 : 0x8000))) {
					throw new InvalidDataException($"Unsupported ZIP entry type for '{entry.FullName}'.");
				}
				using var input = entry.Open();
				await WriteAsync(entry.FullName, directory, mode & 0xFFF, entry.Length, input, ct).ConfigureAwait(false);
			}
		}

		if (layout.IsMac) {
			RestoreMacMetadata(ct);
		}
		foreach (var node in _entries.Values.Reverse()) {
			if (!OperatingSystem.IsWindows() && node.Mode is { } mode && !node.Name.StartsWith(MacMetadata + "/", StringComparison.Ordinal)
				&& node.Name != MacMetadata) {
				File.SetUnixFileMode(Destination(node.Name), mode);
			}
		}
		return Destination(layout.ArchiveRoot);
	}

	private string Destination(string name) {
		string path = Path.GetFullPath(Path.Combine(_stagingRoot, name));
		if (!path.StartsWith(_stagingRoot, StringComparison.Ordinal)) {
			throw new InvalidDataException($"Desktop archive path '{name}' escapes the staging directory.");
		}
		return path;
	}

	private async Task WriteAsync(string name, bool directory, int permissions, long length, Stream? contents, CancellationToken ct) {
		if (directory && name.EndsWith('/')) {
			name = name[..^1];
		}
		string[] parts = name.Split('/');
		bool metadata = layout.IsMac && parts[0] == MacMetadata;
		if (parts.Any(part => !DesktopArchivePaths.IsComponent(part))
			|| (!metadata && parts[0] != layout.ArchiveRoot)
			|| (!directory && parts.Length == 1)) {
			throw new InvalidDataException($"Unsafe or unexpected desktop archive path '{name}'.");
		}
		if ((permissions & 0xE00) != 0 || (directory && length != 0)) {
			throw new InvalidDataException($"Invalid permissions or contents for '{name}'.");
		}
		if (length < 0 || (length > 0 && length > availableBytes())) {
			throw new IOException("There is insufficient free space to prepare the desktop update.");
		}
		string relative = parts[0];
		for (int index = 1; index < parts.Length; index++) {
			Add(relative, directory: true, explicitEntry: false, mode: null);
			relative += "/" + parts[index];
		}
		var mode = permissions == 0 && layout.Platform == "win-x64" ? (UnixFileMode?)null : (UnixFileMode)permissions;
		Add(name, directory, explicitEntry: true, mode);
		if (directory) {
			return;
		}

		using var output = new FileStream(Destination(name), FileMode.CreateNew, FileAccess.Write, FileShare.None);
		if (contents is not null) {
			int count;
			while ((count = await contents.ReadAsync(_buffer, ct).ConfigureAwait(false)) > 0) {
				length -= count;
				if (length < 0) {
					throw new InvalidDataException($"'{name}' exceeds its declared size.");
				}
				await output.WriteAsync(_buffer.AsMemory(0, count), ct).ConfigureAwait(false);
			}
		}
		if (length != 0) {
			throw new InvalidDataException($"'{name}' is incomplete.");
		}
	}

	private void Add(string name, bool directory, bool explicitEntry, UnixFileMode? mode) {
		string key = name.Normalize(NormalizationForm.FormC);
		if (_entries.TryGetValue(key, out var previous)) {
			if (previous.Name != name || previous.Directory != directory || (explicitEntry && previous.ExplicitEntry)) {
				throw new InvalidDataException($"Colliding desktop archive path '{name}'.");
			}
			if (!explicitEntry) {
				return;
			}
		} else if (directory) {
			Directory.CreateDirectory(Destination(name));
		}
		_entries[key] = new Node(name, directory, explicitEntry, mode);
	}

	private void RestoreMacMetadata(CancellationToken ct) {
		foreach (var item in _entries.Values.Where(item => !item.Directory && item.Name.StartsWith(MacMetadata + "/", StringComparison.Ordinal))) {
			ct.ThrowIfCancellationRequested();
			string path = item.Name[(MacMetadata.Length + 1)..];
			int leaf = path.LastIndexOf('/') + 1;
			if (!path.AsSpan(leaf).StartsWith("._", StringComparison.Ordinal)) {
				throw new InvalidDataException($"Unexpected Mac archive metadata '{item.Name}'.");
			}
			string target = path.Remove(leaf, 2);
			if (!_entries.TryGetValue(target.Normalize(NormalizationForm.FormC), out var node) || node.Name != target
				|| (target != layout.ArchiveRoot && !target.StartsWith(layout.ArchiveRoot + "/", StringComparison.Ordinal))) {
				throw new InvalidDataException($"Mac archive metadata has no bundle entry for '{target}'.");
			}
			DesktopMacBundle.RestoreMetadata(Destination(item.Name), Destination(target));
		}
		string metadata = Destination(MacMetadata);
		if (Directory.Exists(metadata)) {
			Directory.Delete(metadata, recursive: true);
		}
	}

	private sealed record Node(string Name, bool Directory, bool ExplicitEntry, UnixFileMode? Mode);
}
