using Sigstore;
using Tuf;

namespace Weavie.Hosting.Desktop;

/// <summary>Refreshes the public Sigstore trust root through TUF for desktop release verification.</summary>
internal sealed class DesktopReleaseTrust(string cacheDirectory) : IDisposable {
	private readonly TufTrustRootProvider _provider = new(TufTrustRootProvider.ProductionUrl,
		new TufTrustRootProviderOptions { Cache = new FileSystemTufCache(cacheDirectory) });

	/// <summary>Returns a verifier with a verified root snapshot that can also be used offline.</summary>
	internal async Task<DesktopProvenanceVerifier> RefreshAsync(CancellationToken cancellationToken) =>
		DesktopProvenanceVerifier.ForWeavieRelease(await _provider.GetTrustRootAsync(cancellationToken));

	/// <inheritdoc />
	public void Dispose() => _provider.Dispose();
}
