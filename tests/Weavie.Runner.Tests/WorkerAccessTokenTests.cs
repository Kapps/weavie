using Xunit;

namespace Weavie.Runner.Tests;

public sealed class WorkerAccessTokenTests {
	// A phone keeps its sign-in across runner restarts and updates, so the derivation can't drift.
	[Fact]
	public void Derivation_has_a_versioned_known_vector() =>
		Assert.Equal("40460270a14332a05df7f27a378406b0", WorkerAccessToken.Derive("0123456789abcdef0123456789abcdef"));

	[Fact]
	public void Derivation_rotates_with_the_runner_and_hides_its_token() {
		string token = WorkerAccessToken.Derive("runner-a");

		Assert.Matches("^[0-9a-f]{32}$", token);
		Assert.NotEqual(token, WorkerAccessToken.Derive("runner-b"));
	}
}
