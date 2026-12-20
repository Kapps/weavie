using System.Security.Cryptography;

namespace Weavie.Hosting.Desktop;

/// <summary>The exact release evidence and offline verifier from discovery.</summary>
internal sealed class DesktopReleaseEvidence(ReadOnlyMemory<byte> manifest, ReadOnlyMemory<byte> proof,
	Func<ReadOnlyMemory<byte>, Stream, CancellationToken, Task> verifier) {
	internal string ManifestSha256 { get; } = Digest(manifest);
	internal ReadOnlyMemory<byte> Manifest => manifest;
	internal ReadOnlyMemory<byte> Proof => proof;
	internal Func<ReadOnlyMemory<byte>, Stream, CancellationToken, Task> Verifier { get; } = verifier;

	internal async Task<DesktopReleaseManifest> ReadVerifiedAsync(DesktopUpdateChannel channel, CancellationToken ct) {
		if (manifest.IsEmpty || proof.IsEmpty || Digest(manifest) != ManifestSha256) {
			throw new InvalidDataException("The retained desktop release evidence is missing or changed.");
		}
		try {
			using var input = new MemoryStream(proof.ToArray(), writable: false);
			await Verifier(manifest, input, ct).ConfigureAwait(false);
			return DesktopReleaseManifest.Read(manifest.Span, channel);
		} catch (Exception error) when (error is not (OperationCanceledException or InvalidDataException)) {
			throw new InvalidDataException("The retained desktop release evidence could not be verified.", error);
		}
	}

	internal async Task RevalidateAsync(DesktopReleaseCandidate candidate, CancellationToken ct) {
		var identity = candidate.Identity;
		var channel = identity.Channel == "stable" ? DesktopUpdateChannel.Stable : DesktopUpdateChannel.Latest;
		var verified = await ReadVerifiedAsync(channel, ct).ConfigureAwait(false);
		var entry = verified.ForPlatform(identity.Platform);
		_ = verified.ReadHistory();
		var archive = candidate.Archive;
		if (verified.IdentityFor(entry.Platform) != identity || entry.Asset != archive.Name || entry.Size != archive.Size || entry.Sha256 != archive.Sha256) {
			throw new InvalidDataException("The downloaded desktop release does not match its authenticated manifest.");
		}
	}

	private static string Digest(ReadOnlyMemory<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes.Span));
}
