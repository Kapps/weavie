using System.Security.Cryptography;
using Sigstore;

namespace Weavie.Hosting.Desktop;

/// <summary>The GitHub repository and workflow ref that may sign an artifact.</summary>
internal sealed record GitHubProvenanceSigner(string Repository, string RepositoryId, string WorkflowPath, string Ref);

/// <summary>Verifies a signed SLSA statement and binds one named subject to its original bytes.</summary>
internal sealed class DesktopProvenanceVerifier {
	internal const string Repository = "Kapps/weavie";
	private const string GitHubIssuer = "https://token.actions.githubusercontent.com";
	private const string StatementType = "https://in-toto.io/Statement/v1";
	private const string PredicateType = "https://slsa.dev/provenance/v1";
	private readonly SigstoreVerifier _verifier;
	private readonly VerificationPolicy _policy;
	private readonly string _subjectName;

	internal DesktopProvenanceVerifier(TrustedRoot trustedRoot, GitHubProvenanceSigner signer, string subjectName) {
		if (trustedRoot.CertificateAuthorities.Count == 0 || trustedRoot.TimestampAuthorities.Count == 0
			|| trustedRoot.TransparencyLogs.Count == 0 || trustedRoot.CtLogs.Count == 0) {
			throw new InvalidDataException("The Sigstore trust root is missing required authorities or logs.");
		}

		_verifier = new SigstoreVerifier(new InMemoryTrustRootProvider(trustedRoot));
		_subjectName = subjectName;
		string repositoryUri = $"https://github.com/{signer.Repository}";
		string workflowUri = $"{repositoryUri}/{signer.WorkflowPath}@{signer.Ref}";
		_policy = new VerificationPolicy {
			RequireTransparencyLog = true,
			RequireSignedCertificateTimestamps = true,
			CertificateIdentity = new CertificateIdentity {
				Issuer = GitHubIssuer,
				SubjectAlternativeName = workflowUri,
				Extensions = new CertificateExtensionPolicy {
					BuildSignerUri = workflowUri,
					SourceRepositoryUri = repositoryUri,
					SourceRepositoryIdentifier = signer.RepositoryId,
					SourceRepositoryRef = signer.Ref,
				},
			},
		};
	}

	/// <summary>Uses the approved release workflow and exact manifest subject name.</summary>
	internal static DesktopProvenanceVerifier ForWeavieRelease(TrustedRoot trustedRoot) =>
		new(trustedRoot, new GitHubProvenanceSigner(Repository, "1269767106", ".github/workflows/release.yml", "refs/heads/main"),
			DesktopReleaseManifest.FileName);

	/// <summary>Throws if the bundle fails verification or has no matching subject for the artifact bytes.</summary>
	internal async Task VerifyAsync(ReadOnlyMemory<byte> artifact, Stream proof, CancellationToken cancellationToken) {
		cancellationToken.ThrowIfCancellationRequested();
		var bundle = SigstoreBundle.Deserialize(proof);
		if (bundle.DsseEnvelope?.PayloadType != "application/vnd.in-toto+json") {
			throw new InvalidDataException("Expected an in-toto provenance envelope.");
		}

		byte[] digest = SHA256.HashData(artifact.Span);
		var (valid, result) = await _verifier.TryVerifyDigestAsync(digest, HashAlgorithmType.Sha256, bundle, _policy, cancellationToken);
		cancellationToken.ThrowIfCancellationRequested();
		if (!valid) {
			throw new InvalidDataException($"Desktop provenance verification failed. {result?.FailureReason}");
		}

		// DSSE verification authenticates the statement. The caller must bind it to the file.
		if (result?.Statement is not { Type: StatementType, PredicateType: PredicateType } statement) {
			throw new InvalidDataException("Expected an in-toto v1 statement with SLSA v1 provenance.");
		}

		var subjects = statement.Subject.Where(subject => subject.Name == _subjectName).Take(2).ToArray();
		if (subjects.Length != 1) {
			throw new InvalidDataException($"Expected exactly one provenance subject named {_subjectName}.");
		}

		if (!subjects[0].Digest.TryGetValue("sha256", out string? expected)
			|| !string.Equals(expected, Convert.ToHexStringLower(digest), StringComparison.OrdinalIgnoreCase)) {
			throw new InvalidDataException($"The SHA-256 digest of {_subjectName} does not match its verified provenance.");
		}
	}
}
