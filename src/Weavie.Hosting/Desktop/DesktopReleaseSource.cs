namespace Weavie.Hosting.Desktop;

/// <summary>Discovers verified catalogs and obtains their chosen archives.</summary>
internal interface IDesktopReleaseSource : IDisposable {
	Task<DesktopReleaseCatalog> ReadAsync(DesktopUpdateChannel channel, string platform, CancellationToken cancellationToken);
	Task<DesktopDownloadedArchive> DownloadAsync(DesktopReleaseCatalog catalog, int build, CancellationToken cancellationToken);
}

internal sealed class DesktopReleaseSource : IDesktopReleaseSource {
	private readonly HttpClient _http = new();
	private readonly string _trustDirectory;
	private readonly DesktopArchiveStore _archives;
	private DesktopProvenanceVerifier? _verifier;

	internal DesktopReleaseSource(string trustDirectory, string archiveDirectory) {
		_trustDirectory = trustDirectory;
		_archives = new DesktopArchiveStore(archiveDirectory, _http);
	}

	public async Task<DesktopReleaseCatalog> ReadAsync(DesktopUpdateChannel channel, string platform, CancellationToken cancellationToken) {
		cancellationToken.ThrowIfCancellationRequested();
		using var trust = new DesktopReleaseTrust(_trustDirectory);
		var verifier = await trust.RefreshAsync(cancellationToken).ConfigureAwait(false);
		var catalog = await new DesktopReleaseFeed(_http, verifier).ReadAsync(channel, platform, cancellationToken).ConfigureAwait(false);
		Volatile.Write(ref _verifier, verifier);
		return catalog;
	}

	public Task<DesktopDownloadedArchive> DownloadAsync(DesktopReleaseCatalog catalog, int build, CancellationToken cancellationToken) {
		var verifier = Volatile.Read(ref _verifier) ?? throw new InvalidOperationException("Check for desktop updates before downloading.");
		return new DesktopReleaseFeed(_http, verifier).DownloadAsync(catalog, build, _archives, cancellationToken);
	}

	public void Dispose() => _http.Dispose();
}
