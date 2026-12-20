using System.Security.Cryptography;
using System.Text.Json;
using Weavie.Hosting.Desktop;

namespace Weavie.Hosting.Tests;

internal static class DesktopFixtureEvidence {
	internal static DesktopReleaseEvidence Create(DesktopPackageIdentity identity, DesktopReleaseArchive archive) {
		var manifest = new DesktopReleaseManifest(identity.Channel, identity.Version, identity.Build, identity.Commit,
			[new(identity.Platform, archive.Name, archive.Size, archive.Sha256)]);
		if (identity.Channel == "stable") {
			manifest = manifest with { History = JsonSerializer.SerializeToElement([], DesktopReleaseJson.Default.DesktopHistoryEntryArray) };
		}
		byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(manifest, DesktopReleaseJson.Default.DesktopReleaseManifest);
		return new(bytes, SHA256.HashData(bytes), Verify);
	}

	private static async Task Verify(ReadOnlyMemory<byte> bytes, Stream proof, CancellationToken ct) {
		using var supplied = new MemoryStream();
		await proof.CopyToAsync(supplied, ct);
		if (!SHA256.HashData(bytes.Span).AsSpan().SequenceEqual(supplied.ToArray())) {
			throw new InvalidDataException("Incorrect fixture proof.");
		}
	}
}
