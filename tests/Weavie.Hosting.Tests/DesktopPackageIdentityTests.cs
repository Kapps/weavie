using System.Text.Json;
using Weavie.Hosting.Desktop;
using Weavie.TestSupport;
using Xunit;

namespace Weavie.Hosting.Tests;

public sealed class DesktopPackageIdentityTests {
	private const string Commit = "0123456789abcdef0123456789abcdef01234567";

	[Theory]
	[InlineData("stable", "linux-x64")]
	[InlineData("latest", "osx-arm64")]
	[InlineData("stable", "win-x64")]
	public void ReleaseReadsIdentityFromItsResources(string channel, string platform) {
		using var resources = new TempDirectory();
		WriteStamp(resources, channel, platform);

		Assert.Equal(new DesktopPackageIdentity(channel, "1.2.3", 104, platform, Commit),
			DesktopPackageIdentity.Load(resources.Path, "1.2.3.104", platform));
	}

	[Fact]
	public void DevelopmentBuildNeverUsesAReleaseStamp() {
		using var resources = new TempDirectory();
		Assert.Null(DesktopPackageIdentity.Load(resources.Path, "1.2.3.0", "linux-x64"));
		WriteStamp(resources, "stable", "linux-x64");
		Assert.Null(DesktopPackageIdentity.Load(resources.Path, "1.2.3.0", "linux-x64"));
	}

	[Theory]
	[InlineData("stable", "1.2.3.105", "linux-x64")]
	[InlineData("stable", "1.2.4.104", "linux-x64")]
	[InlineData("stable", "1.2.3.104", "win-x64")]
	[InlineData("preview", "1.2.3.104", "linux-x64")]
	public void ReleaseRejectsStampForAnotherPackage(string channel, string runningVersion, string runningPlatform) {
		using var resources = new TempDirectory();
		WriteStamp(resources, channel, "linux-x64");

		Assert.Throws<InvalidDataException>(() => DesktopPackageIdentity.Load(resources.Path, runningVersion, runningPlatform));
	}

	[Fact]
	public void ReleaseRequiresACompleteStamp() {
		using var resources = new TempDirectory();
		Assert.Throws<FileNotFoundException>(() => DesktopPackageIdentity.Load(resources.Path, "1.2.3.104", "linux-x64"));
		File.WriteAllText(resources.Combine(DesktopPackageIdentity.FileName), """{"channel":"stable"}""");
		Assert.Throws<JsonException>(() => DesktopPackageIdentity.Load(resources.Path, "1.2.3.104", "linux-x64"));
	}

	private static void WriteStamp(TempDirectory resources, string channel, string platform) =>
		File.WriteAllText(resources.Combine(DesktopPackageIdentity.FileName), $$"""
			{"channel":"{{channel}}","version":"1.2.3","build":104,"platform":"{{platform}}","commit":"{{Commit}}"}
			""");
}
