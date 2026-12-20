using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Weavie.Core;

namespace Weavie.Hosting.Desktop;

// Copied into the baseline's disposable build checkout only. The target package uses the real release source.
internal sealed class DesktopPairReleaseSource : IDesktopReleaseSource {
	private const long Asset = 1;
	private readonly DesktopReleaseCatalog _catalog;
	private readonly HttpClient _http;
	private readonly DesktopArchiveStore _archives;

	internal DesktopPairReleaseSource() {
		string feed = Path.Combine(WeaviePaths.Root, "desktop-pair");
		string[] offer = File.ReadAllLines(Path.Combine(feed, "offer.txt"));
		if (offer.Length != 6 || Path.GetFileName(offer[0]) != offer[0]) {
			throw new InvalidDataException("Invalid desktop pair offer.");
		}
		var identity = new DesktopPackageIdentity("stable", offer[1], int.Parse(offer[2], CultureInfo.InvariantCulture),
			System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier, offer[3]);
		var archive = new DesktopReleaseArchive(Asset, offer[0], long.Parse(offer[4], CultureInfo.InvariantCulture), offer[5]);
		var manifest = new DesktopReleaseManifest(identity.Channel, identity.Version, identity.Build, identity.Commit,
			[new(identity.Platform, archive.Name, archive.Size, archive.Sha256)]) {
			History = JsonSerializer.SerializeToElement([], DesktopReleaseJson.Default.DesktopHistoryEntryArray),
		};
		byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(manifest, DesktopReleaseJson.Default.DesktopReleaseManifest);
		var candidate = new DesktopReleaseCandidate(Asset, identity, archive,
			new(bytes, SHA256.HashData(bytes), VerifyFixtureProofAsync));
		_catalog = new(DesktopUpdateChannel.Stable, candidate, []);
		_http = new(new ArchiveResponse(Path.Combine(feed, offer[0])));
		_archives = new(WeaviePaths.DesktopUpdateArchivesDir, _http);
	}

	public Task<DesktopReleaseCatalog> ReadAsync(DesktopUpdateChannel channel, string platform, CancellationToken ct) {
		ct.ThrowIfCancellationRequested();
		if (channel != _catalog.Channel || platform != _catalog.Head.Identity.Platform) {
			throw new InvalidOperationException("The desktop pair offers one Stable archive for this target.");
		}
		return Task.FromResult(_catalog);
	}

	public Task<DesktopDownloadedArchive> DownloadAsync(DesktopReleaseCatalog catalog, int build, CancellationToken ct) {
		if (!ReferenceEquals(catalog, _catalog) || build != _catalog.Head.Identity.Build) {
			throw new InvalidOperationException("The selected update does not match the desktop pair.");
		}
		return _archives.GetAsync(_catalog.Head, ct);
	}

	public void Dispose() => _http.Dispose();

	private static async Task VerifyFixtureProofAsync(ReadOnlyMemory<byte> bytes, Stream proof, CancellationToken ct) {
		using var supplied = new MemoryStream();
		await proof.CopyToAsync(supplied, ct);
		if (!SHA256.HashData(bytes.Span).AsSpan().SequenceEqual(supplied.ToArray())) {
			throw new InvalidDataException("Incorrect desktop pair fixture proof.");
		}
	}

	private sealed class ArchiveResponse(string path) : HttpMessageHandler {
		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) {
			ct.ThrowIfCancellationRequested();
			using var expected = DesktopReleaseFeed.CreateAssetRequest(Asset);
			if (request.Method != HttpMethod.Get || request.RequestUri != expected.RequestUri) {
				throw new InvalidOperationException("The desktop pair serves its archive only.");
			}
			return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(File.OpenRead(path)) });
		}
	}
}
