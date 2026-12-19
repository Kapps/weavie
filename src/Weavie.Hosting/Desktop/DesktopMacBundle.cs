using Weavie.Core.FileSystem;
using Weavie.Core.Processes;

namespace Weavie.Hosting.Desktop;

internal static class DesktopMacBundle {
	private const string DeveloperIdRequirement =
		"anchor apple generic and identifier \"io.github.kapps.weavie\" and certificate leaf[field.1.2.840.113635.100.6.1.13] exists";

	internal static async Task<string> VerifySignerAsync(string bundle, CancellationToken ct) {
		RequireMac();
		await RunAsync("/usr/bin/codesign", ["--verify", "--deep", "--strict", "-R=" + DeveloperIdRequirement, bundle], ct).ConfigureAwait(false);
		string output = await RunAsync("/usr/bin/codesign", ["--display", "--verbose=4", bundle], ct).ConfigureAwait(false);
		const string prefix = "TeamIdentifier=";
		string? team = output.Split('\n').SingleOrDefault(line => line.StartsWith(prefix, StringComparison.Ordinal))?[prefix.Length..].Trim();
		if (team is not { Length: 10 } || !team.All(character => char.IsAsciiLetterUpper(character) || char.IsAsciiDigit(character))) {
			throw new InvalidDataException("The Mac desktop app does not have a valid Developer ID team.");
		}
		return team;
	}

	internal static Task VerifyDistributionAsync(string bundle, CancellationToken ct) {
		RequireMac();
		return RunAsync("/usr/bin/syspolicy_check", ["distribution", bundle], ct);
	}

	internal static void RestoreMetadata(string source, string destination) {
		RequireMac();
		MacFileMetadata.RestoreAppleDouble(source, destination);
	}

	private static async Task<string> RunAsync(string tool, string[] arguments, CancellationToken ct) {
		var result = await ProcessCapture.RunAsync(new ProcessCaptureRequest { FileName = tool, Arguments = arguments }, ct).ConfigureAwait(false);
		if (result.ExitCode != 0) {
			throw new InvalidDataException($"Mac desktop bundle verification failed in {Path.GetFileName(tool)}.", result.StartFailure);
		}
		return result.StdErr;
	}

	private static void RequireMac() {
		if (!OperatingSystem.IsMacOS()) {
			throw new PlatformNotSupportedException("Mac desktop bundles must be prepared on macOS.");
		}
	}

}
