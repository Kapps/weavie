using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Weavie.Hosting.Desktop;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record DesktopManifestArchive(string Platform, string Asset, long Size, string Sha256);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record DesktopHistoryEntry(string Tag, int Build, string Sha256);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record DesktopReleaseManifest(string Channel, string Version, int Build, string Commit, DesktopManifestArchive?[] Platforms) {
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public JsonElement History { get; init; }

	internal const string FileName = "desktop-manifest.json";
	internal const string ProofName = "desktop-manifest.sigstore.json";

	internal static DesktopReleaseManifest Read(ReadOnlySpan<byte> bytes, DesktopUpdateChannel channel) {
		var manifest = JsonSerializer.Deserialize(bytes, DesktopReleaseJson.Default.DesktopReleaseManifest);
		if (manifest is null || manifest.Channel != (channel == DesktopUpdateChannel.Stable ? "stable" : "latest")
			|| manifest.Build <= 0 || !TryParseVersion(manifest.Version, out _) || !IsHash(manifest.Commit, 40)) {
			throw new InvalidDataException("The desktop manifest has an invalid release identity.");
		}
		return manifest;
	}

	internal DesktopPackageIdentity IdentityFor(string platform) => new(Channel, Version, Build, platform, Commit);

	internal DesktopManifestArchive ForPlatform(string platform) {
		HashSet<string> platforms = new(StringComparer.Ordinal);
		HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
		DesktopManifestArchive? selected = null;
		foreach (var entry in Platforms) {
			if (entry is null || string.IsNullOrWhiteSpace(entry.Platform) || !platforms.Add(entry.Platform)
				|| string.IsNullOrEmpty(entry.Asset) || !IsAssetName(entry.Asset) || !names.Add(entry.Asset)
				|| entry.Size <= 0 || !IsHash(entry.Sha256, 64)) {
				throw new InvalidDataException("The desktop manifest has an invalid or duplicate archive entry.");
			}
			if (entry.Platform == platform) {
				selected = entry;
			}
		}
		return selected ?? throw new InvalidDataException($"This desktop release has no archive for {platform}.");
	}

	internal ImmutableArray<DesktopHistoryEntry> ReadHistory() {
		if (Channel == "latest" && History.ValueKind == JsonValueKind.Undefined) {
			return [];
		}
		if (Channel != "stable" || History.ValueKind != JsonValueKind.Array) {
			throw new InvalidDataException("The desktop manifest has an invalid history for its channel.");
		}

		var history = History.Deserialize(DesktopReleaseJson.Default.DesktopHistoryEntryArray)
			?? throw new InvalidDataException("The Stable history must be an array.");
		var headVersion = System.Version.Parse(Version);
		var previousVersion = new Version();
		int previousBuild = 0;
		var entries = ImmutableArray.CreateBuilder<DesktopHistoryEntry>(history.Length);
		foreach (var entry in history) {
			if (entry is null || !TryParseTag(entry.Tag, out var version) || version <= previousVersion || version >= headVersion
				|| entry.Build <= previousBuild || entry.Build >= Build || !IsHash(entry.Sha256, 64)) {
				throw new InvalidDataException("The desktop manifest has an invalid or unordered Stable history entry.");
			}
			entries.Add(entry);
			previousBuild = entry.Build;
			previousVersion = version;
		}
		return entries.MoveToImmutable();
	}

	internal static bool TryParseTag(string tag, out Version version) => TryParseVersion(tag.StartsWith('v') ? tag[1..] : "", out version);

	internal static bool IsHash(string? value, int length) => value?.Length == length && value.All(char.IsAsciiHexDigitLower);

	private static bool TryParseVersion(string text, out Version version) {
		if (System.Version.TryParse(text, out var parsed) && parsed.Build >= 0 && parsed.Revision < 0 && parsed.ToString(3) == text) {
			version = parsed;
			return true;
		}
		version = new Version();
		return false;
	}

	private static bool IsAssetName(string name) => name is not ("." or "..")
		&& name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_');
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, RespectRequiredConstructorParameters = true,
	RespectNullableAnnotations = true, AllowDuplicateProperties = false)]
[JsonSerializable(typeof(DesktopReleaseManifest))]
[JsonSerializable(typeof(DesktopHistoryEntry[]))]
[JsonSerializable(typeof(GitHubDesktopRelease))]
[JsonSerializable(typeof(GitHubDesktopRef))]
[JsonSerializable(typeof(GitHubDesktopTag))]
[JsonSerializable(typeof(DesktopStablePlan))]
internal sealed partial class DesktopReleaseJson : JsonSerializerContext;
