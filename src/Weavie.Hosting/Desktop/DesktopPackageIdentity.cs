using System.Text.Json;
using System.Text.Json.Serialization;

namespace Weavie.Hosting.Desktop;

/// <summary>The release identity packaged alongside the desktop app.</summary>
internal sealed partial record DesktopPackageIdentity(string Channel, string Version, int Build, string Platform, string Commit) {
	internal const string FileName = "desktop-release.json";

	/// <summary>Reads the packaged identity for a release build. Build zero is ineligible even if a stamp is present.</summary>
	internal static DesktopPackageIdentity? Load(string resourcesDirectory, string runningVersion, string platform) {
		var running = System.Version.Parse(runningVersion);
		if (running.Revision == 0) {
			return null;
		}

		using var file = File.OpenRead(Path.Combine(resourcesDirectory, FileName));
		return Read(file, running, platform);
	}

	internal static DesktopPackageIdentity Read(Stream file, Version running, string platform) {
		var stamp = JsonSerializer.Deserialize(file, StampJson.Default.DesktopPackageIdentity);
		if (stamp is null
			|| stamp.Channel is not ("stable" or "latest")
			|| stamp.Build <= 0 || stamp.Build != running.Revision || stamp.Version != running.ToString(3)
			|| stamp.Platform != platform
			|| stamp.Commit.Length != 40 || !stamp.Commit.All(char.IsAsciiHexDigitLower)) {
			throw new InvalidDataException("The desktop release stamp does not match the running package.");
		}

		return stamp;
	}

	[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, RespectRequiredConstructorParameters = true,
		RespectNullableAnnotations = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
	[JsonSerializable(typeof(DesktopPackageIdentity))]
	private sealed partial class StampJson : JsonSerializerContext;
}
