using System.Security.Cryptography;
using System.Text;

namespace Weavie.Runner;

/// <summary>Derives the stable credential every worker of one runner accepts, apart from the runner's own.</summary>
internal static class WorkerAccessToken {
	private const string Purpose = "weavie/worker-access-token/v2";

	public static string Derive(string runnerToken) {
		ArgumentException.ThrowIfNullOrEmpty(runnerToken);
		byte[] digest = HMACSHA256.HashData(Encoding.UTF8.GetBytes(runnerToken), Encoding.UTF8.GetBytes(Purpose));
		return Convert.ToHexString(digest.AsSpan(0, 16)).ToLowerInvariant();
	}
}
