namespace Weavie.Hosting.Desktop;

/// <summary>Obtains a verified catalog within the lifetime of one desktop check.</summary>
internal interface IDesktopReleaseDiscovery : IDisposable {
	Task<DesktopReleaseCatalog> ReadAsync(DesktopUpdateChannel channel, string platform, CancellationToken cancellationToken);
}

internal sealed class DesktopReleaseDiscovery(string trustDirectory) : IDesktopReleaseDiscovery {
	private readonly HttpClient _http = new();

	public async Task<DesktopReleaseCatalog> ReadAsync(DesktopUpdateChannel channel, string platform, CancellationToken cancellationToken) {
		cancellationToken.ThrowIfCancellationRequested();
		using var trust = new DesktopReleaseTrust(trustDirectory);
		var verifier = await trust.RefreshAsync(cancellationToken).ConfigureAwait(false);
		return await new DesktopReleaseFeed(_http, verifier).ReadAsync(channel, platform, cancellationToken).ConfigureAwait(false);
	}

	public void Dispose() => _http.Dispose();
}
