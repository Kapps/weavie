using System.Text.Json.Nodes;
using Sigstore;
using Weavie.Hosting.Desktop;
using Xunit;

namespace Weavie.Hosting.Tests;

public sealed class DesktopProvenanceTests {
	private const string SubjectName = "checksums.txt";
	private static readonly GitHubProvenanceSigner Signer = new(
		"awslabs/aidlc-workflows", "1096054771", ".github/workflows/release.yml", "refs/tags/v2.12.0");

	[Fact]
	public Task AcceptsTheArtifactFromTheVerifiedWorkflow() =>
		VerifyAsync(new DesktopProvenanceVerifier(LoadRoot(), Signer, SubjectName), Artifact());

	[Fact]
	public async Task ValidSignatureDoesNotAuthorizeChangedArtifactBytes() {
		byte[] artifact = Artifact();
		artifact[0] ^= 1;
		var verifier = new DesktopProvenanceVerifier(LoadRoot(), Signer, SubjectName);

		var failure = await Assert.ThrowsAsync<InvalidDataException>(() => VerifyAsync(verifier, artifact));
		Assert.Contains("digest of checksums.txt does not match", failure.Message, StringComparison.Ordinal);
	}

	[Fact]
	public async Task MatchingDigestDoesNotAuthorizeADifferentSubjectName() {
		var verifier = new DesktopProvenanceVerifier(LoadRoot(), Signer, "desktop-manifest.json");

		var failure = await Assert.ThrowsAsync<InvalidDataException>(() => VerifyAsync(verifier, Artifact()));
		Assert.Contains("exactly one provenance subject named desktop-manifest.json", failure.Message, StringComparison.Ordinal);
	}

	[Theory]
	[InlineData("2", ".github/workflows/release.yml", "refs/tags/v2.12.0")]
	[InlineData("1096054771", ".github/workflows/other.yml", "refs/tags/v2.12.0")]
	[InlineData("1096054771", ".github/workflows/release.yml", "refs/heads/main")]
	public async Task RejectsTheWrongRepositoryIdWorkflowOrRef(string repositoryId, string workflowPath, string gitRef) {
		var verifier = new DesktopProvenanceVerifier(LoadRoot(),
			Signer with { RepositoryId = repositoryId, WorkflowPath = workflowPath, Ref = gitRef }, SubjectName);

		var failure = await Assert.ThrowsAsync<InvalidDataException>(() => VerifyAsync(verifier, Artifact()));
		Assert.Contains("does not match", failure.Message, StringComparison.OrdinalIgnoreCase);
	}

	[Fact]
	public async Task RejectsAPublicBundleForAnotherRepositoryUnderTheWeaviePolicy() {
		var verifier = DesktopProvenanceVerifier.ForWeavieRelease(LoadRoot());

		var failure = await Assert.ThrowsAsync<InvalidDataException>(() => VerifyAsync(verifier, Artifact()));
		Assert.Contains("Certificate SAN", failure.Message, StringComparison.Ordinal);
	}

	[Fact]
	public async Task RejectsTheCertificateWithADifferentTrustedAuthority() {
		var original = LoadRoot();
		var untrusted = new TrustedRoot {
			CertificateAuthorities = original.TimestampAuthorities,
			TransparencyLogs = original.TransparencyLogs,
			CtLogs = original.CtLogs,
			TimestampAuthorities = original.TimestampAuthorities,
		};
		var verifier = new DesktopProvenanceVerifier(untrusted, Signer, SubjectName);

		var failure = await Assert.ThrowsAsync<InvalidDataException>(() => VerifyAsync(verifier, Artifact()));
		Assert.StartsWith("Desktop provenance verification failed.", failure.Message, StringComparison.Ordinal);
	}

	[Fact]
	public void RejectsAnIncompleteTrustRoot() =>
		Assert.Throws<InvalidDataException>(() => new DesktopProvenanceVerifier(new TrustedRoot(), Signer, SubjectName));

	[Fact]
	public async Task RejectsTheBundleWithoutTransparencyEvidence() {
		var json = JsonNode.Parse(File.ReadAllText(Fixture("provenance.json")))!.AsObject();
		Assert.True(json["verificationMaterial"]!.AsObject().Remove("tlogEntries"));
		using var proof = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json.ToJsonString()));
		var verifier = new DesktopProvenanceVerifier(LoadRoot(), Signer, SubjectName);

		await Assert.ThrowsAsync<InvalidDataException>(() => verifier.VerifyAsync(Artifact(), proof, CancellationToken.None));
	}

	private static async Task VerifyAsync(DesktopProvenanceVerifier verifier, byte[] artifact) {
		using var proof = File.OpenRead(Fixture("provenance.json"));
		await verifier.VerifyAsync(artifact, proof, CancellationToken.None);
	}

	private static byte[] Artifact() => File.ReadAllBytes(Fixture(SubjectName));
	private static TrustedRoot LoadRoot() => TrustedRoot.Deserialize(File.ReadAllText(Fixture("trusted-root.json")));
	private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "DesktopProvenance", name);
}
