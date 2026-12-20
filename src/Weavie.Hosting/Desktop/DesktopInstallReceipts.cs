using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Weavie.Core;
using Weavie.Core.FileSystem;

namespace Weavie.Hosting.Desktop;

/// <summary>Anchors an updater outcome to a plan accepted through the same-user handoff.</summary>
internal sealed class DesktopInstallReceipts(string root) {
	internal static DesktopInstallReceipts ForUser() => new(WeaviePaths.DesktopUpdateInstallsDir);

	internal void Record(DesktopPreparedReplacement prepared) {
		string directory = DirectoryFor(prepared.InstalledRoot);
		SecureFile.CreateDirectory(directory);
		DesktopInstallLayout.RequireOrdinary(new DirectoryInfo(directory));
		string path = Path.Combine(directory, $"{prepared.Plan.StagingId:N}.json");
		using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
		JsonSerializer.Serialize(stream, prepared.Plan, DesktopInstallHandoffJson.Default.DesktopReplacementPlan);
		stream.Flush(flushToDisk: true);
		DesktopDirectoryChanges.FlushDirectory(directory);
	}

	internal IEnumerable<string> ForInstallation(string installed) {
		string directory = DirectoryFor(installed);
		if (!Directory.Exists(directory)) {
			return [];
		}
		DesktopInstallLayout.RequireOrdinary(new DirectoryInfo(directory));
		return Directory.EnumerateFiles(directory, "*.json").Where(path =>
			Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out _));
	}

	private string DirectoryFor(string installed) {
		string key = OperatingSystem.IsWindows() ? installed.ToUpperInvariant() : installed;
		return Path.Combine(root, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key))));
	}
}
