using System.Text.Json;
using System.Text.Json.Serialization;
using Sigstore;
using Weavie.Core;

namespace Weavie.Hosting.Desktop.Updates;

/// <summary>
/// Reads the statement <c>release.yml</c> signs for a release: the plan it was built from, bound to the name and
/// SHA-256 of every archive.
/// </summary>
internal static class ReleaseAttestation {
	private const string PredicateType = "https://github.com/Kapps/weavie/release-plan/v1";
	private const string Workflow = "https://github.com/Kapps/weavie/.github/workflows/release.yml@refs/heads/main";
	private const string RepositoryId = "1269767106";

	// ProductionUrl accepts only TLS 1.3, which .NET lacks on macOS and Windows 10. This is the bucket behind it.
	private static readonly Uri Keys = new("https://sigstore-tuf-root.storage.googleapis.com/");

	/// <summary>The signed plan and the digest it gives the one archive whose name starts with <paramref name="archivePrefix"/>.</summary>
	internal static async Task<(ReleasePlan Plan, string Sha256)> ReadAsync(
		string json, string archivePrefix, Func<SigstoreBundle, string, CancellationToken, Task> verify, CancellationToken ct) {
		var bundle = SigstoreBundle.Deserialize(json);
		var statement = JsonSerializer.Deserialize((bundle.DsseEnvelope?.Payload ?? default).Span, ReleaseJson.Default.ReleaseStatement);
		// Of a bundle that also signs a plain message, the library checks only that, not the statement read here.
		if (bundle.MessageSignature is not null || statement?.PredicateType != PredicateType) {
			throw new InvalidDataException("The release's signed statement isn't a Weavie release plan.");
		}

		string sha256 = statement.Subject.Single(subject => subject.Name.StartsWith(archivePrefix, StringComparison.Ordinal)).Digest.Sha256;
		await verify(bundle, sha256, ct).ConfigureAwait(false);
		return (statement.Predicate, sha256);
	}

	/// <summary>
	/// Throws unless the release workflow on main signed <paramref name="bundle"/>, by Sigstore's public trust root,
	/// fetched through <paramref name="http"/>.
	/// </summary>
	internal static async Task VerifySignatureAsync(HttpClient http, SigstoreBundle bundle, string sha256, CancellationToken ct) {
		using var tuf = new TufTrustRootProvider(TufTrustRootProvider.ProductionUrl, new TufTrustRootProviderOptions {
			Cache = new Tuf.FileSystemTufCache(WeaviePaths.Internal("sigstore")),
			Repository = new Tuf.HttpTufRepository(http, Keys, new Uri(Keys, "targets/")),
		});
		// Fetched here because the verifier reports a root it couldn't fetch as an invalid signature.
		var trust = new InMemoryTrustRootProvider(await tuf.GetTrustRootAsync(ct).ConfigureAwait(false));
		await VerifySignatureAsync(bundle, sha256, trust, Workflow, ct).ConfigureAwait(false);
	}

	internal static async Task VerifySignatureAsync(
		SigstoreBundle bundle, string sha256, ITrustRootProvider trust, string workflow, CancellationToken ct) {
		var policy = new VerificationPolicy {
			RequireTransparencyLog = true,
			RequireSignedCertificateTimestamps = true,
			CertificateIdentity = new CertificateIdentity {
				Issuer = "https://token.actions.githubusercontent.com",
				SubjectAlternativeName = workflow,
				Extensions = new CertificateExtensionPolicy { SourceRepositoryIdentifier = RepositoryId },
			},
		};
		// This proves who signed the statement. It accepts a digest the statement doesn't name, so callers compare theirs.
		var (valid, result) = await new SigstoreVerifier(trust).TryVerifyDigestAsync(
			Convert.FromHexString(sha256), HashAlgorithmType.Sha256, bundle, policy, ct).ConfigureAwait(false);
		if (!valid) {
			throw new InvalidDataException($"The release's signature isn't valid. {result?.FailureReason}");
		}
	}
}

/// <summary>What <c>release_plan.py</c> planned and the release workflow signed.</summary>
internal sealed record ReleasePlan(int Build, string Version, string Channel);

internal sealed record ReleaseStatement([property: JsonPropertyName("predicateType")] string PredicateType, IReadOnlyList<ReleaseSubject> Subject, ReleasePlan Predicate);

internal sealed record ReleaseSubject(string Name, ReleaseDigest Digest);

internal sealed record ReleaseDigest(string Sha256);

/// <summary>A release as GitHub's API lists it.</summary>
internal sealed record GitHubRelease(string TagName, bool Draft, bool Prerelease, IReadOnlyList<GitHubAsset> Assets);

internal sealed record GitHubAsset(long Id, string Name, Uri BrowserDownloadUrl);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower, RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true)]
[JsonSerializable(typeof(ReleaseStatement))]
[JsonSerializable(typeof(GitHubRelease))]
[JsonSerializable(typeof(IReadOnlyList<GitHubRelease>))]
internal sealed partial class ReleaseJson : JsonSerializerContext;
