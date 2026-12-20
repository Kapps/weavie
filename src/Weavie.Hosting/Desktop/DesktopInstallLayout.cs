using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Weavie.Core.FileSystem;

namespace Weavie.Hosting.Desktop;

internal sealed class DesktopInstallLayout {
	internal const string MacPtyLibrary = "Contents/MacOS/libweavie_pty.dylib";
	private readonly string _entryPoint;
	private readonly string _resources;

	internal DesktopInstallLayout(string platform) {
		(_entryPoint, _resources) = platform switch {
			"win-x64" => ("Weavie.exe", ""),
			"linux-x64" => ("Weavie", ""),
			"osx-arm64" => ("Contents/MacOS/Weavie", "Contents/Resources"),
			_ => throw new InvalidDataException($"Unsupported desktop installation platform '{platform}'."),
		};
		Platform = platform;
	}

	internal string Platform { get; }
	internal bool IsMac => Platform == "osx-arm64";
	internal string ArchiveRoot => IsMac ? "Weavie.app" : "Weavie";
	internal string ExecutablePath(string installedRoot) => Path.Combine(installedRoot, _entryPoint);
	internal string StampPath => Path.Combine(_resources, DesktopPackageIdentity.FileName);
	internal string HelperPath => Platform switch {
		"win-x64" => "weavie-desktop-updater.exe",
		"osx-arm64" => "Contents/MacOS/weavie-desktop-updater",
		_ => "weavie-desktop-updater",
	};

	internal string FindInstalledRoot(string executable) {
		if (!Path.IsPathFullyQualified(executable)) {
			throw new InvalidDataException("The desktop executable must have an absolute path.");
		}
		string path = Path.GetFullPath(executable);
		string entryPoint = _entryPoint.Replace('/', Path.DirectorySeparatorChar);
		var comparison = Platform == "win-x64" ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
		if (!path.EndsWith(Path.DirectorySeparatorChar + entryPoint, comparison)) {
			throw new InvalidDataException("The desktop executable is outside the packaged installation layout.");
		}
		string root = Path.TrimEndingDirectorySeparator(path[..^entryPoint.Length]);
		var directory = new DirectoryInfo(root);
		if (directory.Parent is null || (IsMac && !directory.Name.EndsWith(".app", StringComparison.Ordinal))) {
			throw new InvalidDataException("The desktop executable does not identify a replaceable installation.");
		}
		RequireOrdinary(directory);
		RequireOrdinary(new FileInfo(path));
		return Path.Combine(PhysicalPath.Resolve(directory.Parent.FullName), directory.Name);
	}

	internal async Task<DesktopTreeSnapshot> InspectAsync(string root, DesktopPackageIdentity expected, CancellationToken ct) {
		Dictionary<string, bool> entries = new(StringComparer.Ordinal);
		HashSet<string> portableNames = new(StringComparer.OrdinalIgnoreCase);
		var directory = new DirectoryInfo(root);
		RequireOrdinary(directory);
		Collect(directory, "");
		if (Platform == "win-x64") {
			RequireFile(_entryPoint);
		} else {
			RequireExecutable(_entryPoint);
		}
		if (Platform == "linux-x64") {
			RequireExecutable(HelperPath);
		}
		string stamp = StampPath.Replace(Path.DirectorySeparatorChar, '/');
		RequireFile(stamp);
		RequireFile(Path.Combine(_resources, "wwwroot/index.html").Replace(Path.DirectorySeparatorChar, '/'));
		if (IsMac) {
			RequireExecutable(HelperPath);
			RequireFile(MacPtyLibrary);
			RequireFile("Contents/Info.plist");
			RequireFile("Contents/_CodeSignature/CodeResources");
		} else {
			RequireFile(DesktopInstallInventory.FileName);
			using var stream = SecureFile.OpenRegularRead(root, DesktopInstallInventory.FileName);
			var ownership = JsonSerializer.Deserialize(stream, DesktopInstallInventoryJson.Default.DesktopInstallInventory)
				?? throw new InvalidDataException("The desktop file inventory is missing.");
			if (!Matches(ownership.Files, isDirectory: false) || !Matches(ownership.Directories, isDirectory: true)) {
				throw new InvalidDataException("The desktop tree differs from its owned-file inventory. Move any additions out of the installation before updating.");
			}
		}
		using var stampFile = SecureFile.OpenRegularRead(root, stamp);
		if (DesktopPackageIdentity.Read(stampFile, Version.Parse($"{expected.Version}.{expected.Build}"), Platform) != expected) {
			throw new InvalidDataException("The desktop tree has a different release stamp.");
		}

		List<DesktopTreeEntry> snapshot = new(entries.Count + 1) { SnapshotEntry("", root, true, null) };
		foreach (var (name, isDirectory) in entries.OrderBy(entry => entry.Key, StringComparer.Ordinal)) {
			ct.ThrowIfCancellationRequested();
			string path = Path.Combine(root, name);
			string? digest = null;
			if (!isDirectory) {
				using var input = SecureFile.OpenRegularRead(root, name);
				digest = Convert.ToHexStringLower(await SHA256.HashDataAsync(input, ct).ConfigureAwait(false));
			}
			snapshot.Add(SnapshotEntry(name, path, isDirectory, digest));
		}
		return new DesktopTreeSnapshot(snapshot);

		void Collect(DirectoryInfo parent, string relative) {
			foreach (var child in parent.EnumerateFileSystemInfos()) {
				ct.ThrowIfCancellationRequested();
				RequireOrdinary(child);
				string name = relative + child.Name;
				if (!DesktopArchivePaths.IsComponent(child.Name) || !portableNames.Add(name.Normalize(NormalizationForm.FormC))) {
					throw new InvalidDataException($"Ambiguous name in the desktop tree: '{name}'.");
				}
				bool isDirectory = child.Attributes.HasFlag(FileAttributes.Directory);
				entries.Add(name, isDirectory);
				if (isDirectory) {
					Collect(new DirectoryInfo(child.FullName), name + "/");
				}
			}
		}

		void RequireExecutable(string name) {
			RequireFile(name);
			if (!OperatingSystem.IsWindows()
				&& !File.GetUnixFileMode(Path.Combine(root, name)).HasFlag(UnixFileMode.UserExecute)) {
				throw new InvalidDataException($"The desktop package component '{name}' is missing its executable bit.");
			}
		}

		void RequireFile(string name) {
			if (!entries.TryGetValue(name, out bool isDirectory) || isDirectory) {
				throw new InvalidDataException($"The desktop tree is missing '{name}'.");
			}
		}

		bool Matches(string[] inventory, bool isDirectory) {
			var names = inventory.ToHashSet(StringComparer.Ordinal);
			return names.Count == inventory.Length && names.SetEquals(entries.Where(entry => entry.Value == isDirectory).Select(entry => entry.Key));
		}
	}

	internal static void RequireOrdinary(FileSystemInfo entry) {
		if (entry.LinkTarget is not null || (entry.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Device)) != 0) {
			throw new InvalidDataException($"The desktop installation contains a link or special path: '{entry.FullName}'.");
		}
	}

	private static DesktopTreeEntry SnapshotEntry(string name, string path, bool directory, string? digest) =>
		new(name, directory, OperatingSystem.IsWindows() ? null : File.GetUnixFileMode(path), File.GetLastWriteTimeUtc(path), digest);
}

internal sealed record DesktopTreeSnapshot(IReadOnlyList<DesktopTreeEntry> Entries) {
	internal bool Matches(DesktopTreeSnapshot other) => Entries.SequenceEqual(other.Entries);

	internal string Fingerprint() => Convert.ToHexStringLower(SHA256.HashData(
		JsonSerializer.SerializeToUtf8Bytes(this, DesktopInstallInventoryJson.Default.DesktopTreeSnapshot)));
}

internal sealed record DesktopTreeEntry(string Name, bool Directory, UnixFileMode? Mode, DateTime LastWrite, string? Sha256);

internal sealed record DesktopInstallInventory(string[] Files, string[] Directories) {
	internal const string FileName = "desktop-files.json";
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, RespectRequiredConstructorParameters = true,
	RespectNullableAnnotations = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
[JsonSerializable(typeof(DesktopInstallInventory))]
[JsonSerializable(typeof(DesktopTreeSnapshot))]
internal sealed partial class DesktopInstallInventoryJson : JsonSerializerContext;
