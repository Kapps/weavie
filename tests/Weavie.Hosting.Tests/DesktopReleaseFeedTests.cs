using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Weavie.Hosting.Desktop;
using Xunit;

namespace Weavie.Hosting.Tests;

public sealed class DesktopReleaseFeedTests {
	private const string Linux = "linux-x64";
	private const string Windows = "win-x64";
	private const string Mac = "osx-arm64";
	private const string Latest = "main-latest";
	private const string Manifest = "desktop-manifest.json";
	private const string Proof = "desktop-manifest.sigstore.json";
	private static readonly Release Older = new(20, "v0.6.1", 108, new string('a', 40));
	private static readonly Release Head = new(30, "v0.6.2", 110, new string('b', 40));
	private static readonly Release Rolling = new(40, Latest, 112, new string('c', 40));

	[Fact]
	public async Task ResolvesTheBuildChosenFromThePromotedStableIndex() {
		using var api = new FixtureFeed();
		byte[] older = AddStableHistory(api);

		var catalog = await api.Feed.ReadAsync(DesktopUpdateChannel.Stable, Linux, CancellationToken.None);
		Assert.Equal(Head.Build, catalog.Head.Identity.Build);
		Assert.Equal([Older.Build, Head.Build], catalog.Offers.Stable);
		Assert.Null(catalog.Offers.Latest);
		Assert.DoesNotContain($"releases/tags/{Older.Tag}", api.Requests);
		var selected = DesktopUpdateSelector.Select(104, catalog.Channel, catalog.Offers, [new DesktopWorkerBuild(108, true)], false);
		var candidate = await api.Feed.ResolveAsync(catalog, Assert.IsType<int>(selected.Build), CancellationToken.None);

		Assert.Equal(new DesktopPackageIdentity("stable", "0.6.1", Older.Build, Linux, Older.Commit), candidate.Identity);
		Assert.Equal(Older.Id, candidate.ReleaseId);
		Assert.Equal(Older.AssetId(3), candidate.Archive.AssetId);
		Assert.Equal(older, candidate.Evidence.Manifest.ToArray());
		Assert.Equal(SHA256.HashData(older), candidate.Evidence.Proof.ToArray());
		Assert.Equal(2, api.Verifications);
		using var request = candidate.Archive.CreateRequest();
		Assert.Equal($"https://api.github.com/repos/Kapps/weavie/releases/assets/{Older.AssetId(3)}", request.RequestUri?.AbsoluteUri);
		Assert.Equal("application/octet-stream", Assert.Single(request.Headers.Accept).MediaType);
		await Assert.ThrowsAsync<InvalidDataException>(() => api.Feed.ResolveAsync(catalog, 109, CancellationToken.None));
		Assert.DoesNotContain("releases", api.Requests);
		Assert.DoesNotContain($"releases/assets/{Older.AssetId(3)}", api.Requests);
	}

	[Fact]
	public async Task RejectsAnAuthenticatedHistoricalManifestWithADifferentIndexedDigest() {
		using var api = new FixtureFeed();
		AddStableHistory(api);
		var catalog = await api.Feed.ReadAsync(DesktopUpdateChannel.Stable, Linux, CancellationToken.None);
		api.AddRelease(Older, MakeManifest(Older, history: [], platforms: [Linux, Mac]));

		var error = await Assert.ThrowsAsync<InvalidDataException>(() => api.Feed.ResolveAsync(catalog, Older.Build, CancellationToken.None));
		Assert.Contains("digest in the Stable index", error.Message, StringComparison.Ordinal);
		Assert.DoesNotContain($"releases/assets/{Older.AssetId(1)}", api.Requests);
	}

	[Fact]
	public async Task DownloadsTheSelectedHistoricalArchiveUsingItsOwnVerifiedEvidence() {
		using var temp = new TempDirectory("desktop-historical-download");
		using var api = new FixtureFeed();
		byte[] manifest = AddStableHistory(api);
		var catalog = await api.Feed.ReadAsync(DesktopUpdateChannel.Stable, Linux, CancellationToken.None);

		var downloaded = await api.Feed.DownloadAsync(catalog, Older.Build, api.Archives(temp.Path), CancellationToken.None);

		Assert.Equal(Older.Id, downloaded.Release.ReleaseId);
		Assert.Equal(Older.AssetId(3), downloaded.Release.Archive.AssetId);
		Assert.Equal(manifest, downloaded.Release.Evidence.Manifest.ToArray());
		Assert.Equal(SHA256.HashData(manifest), downloaded.Release.Evidence.Proof.ToArray());
		Assert.Equal(FixtureFeed.ArchiveBytes, File.ReadAllBytes(downloaded.Path));
		Assert.Contains($"releases/assets/{Older.AssetId(3)}", api.Requests);
		Assert.DoesNotContain($"releases/assets/{Head.AssetId(3)}", api.Requests);
	}

	[Fact]
	public async Task AVerifiedLatestArchiveIsWithheldIfTheReleaseMovesDuringTheTransfer() {
		using var temp = new TempDirectory("desktop-latest-download");
		using var api = new FixtureFeed();
		api.AddRelease(Rolling, MakeManifest(Rolling));
		api.Ref(Latest, "commit", Rolling.Commit);
		var catalog = await api.Feed.ReadAsync(DesktopUpdateChannel.Latest, Linux, CancellationToken.None);
		var next = Rolling with { Id = Rolling.Id + 1, Build = 114 };
		api.Respond($"releases/assets/{Rolling.AssetId(3)}", () => {
			api.AddRelease(next, MakeManifest(next));
			return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(FixtureFeed.ArchiveBytes) };
		});

		await Assert.ThrowsAsync<DesktopLatestMovedException>(() => api.Feed.DownloadAsync(catalog, Rolling.Build, api.Archives(temp.Path), CancellationToken.None));
		Assert.DoesNotContain($"releases/assets/{next.AssetId(3)}", api.Requests);
		Assert.Empty(Directory.GetFiles(temp.Path, "*.part"));
	}

	[Fact]
	public async Task RejectsAnEmptyIndexAfterBootstrap() {
		using var api = new FixtureFeed();
		AddStableHistory(api);
		api.AddRelease(Head, MakeManifest(Head, history: []));

		var error = await Assert.ThrowsAsync<InvalidDataException>(() => api.Feed.ReadAsync(DesktopUpdateChannel.Stable, Linux, CancellationToken.None));
		Assert.Contains("promoted predecessor", error.Message, StringComparison.Ordinal);
	}

	[Theory]
	[InlineData("build")]
	[InlineData("source")]
	public async Task RejectsAManifestThatDisagreesWithTheAnnotatedStablePlan(string field) {
		using var api = new FixtureFeed();
		api.AddVersion(Head, predecessor: null);
		api.Ref("stable", "tag", Head.TagSha);
		var changed = field == "build" ? Head with { Build = 109 } : Head with { Commit = Older.Commit };
		api.AddRelease(Head, MakeManifest(changed, history: []));

		var error = await Assert.ThrowsAsync<InvalidDataException>(() => api.Feed.ReadAsync(DesktopUpdateChannel.Stable, Linux, CancellationToken.None));
		Assert.Contains("does not match the Stable plan", error.Message, StringComparison.Ordinal);
	}

	[Fact]
	public async Task RediscoversLatestWhenAPinnedAssetDisappearsDuringPromotion() {
		using var api = new FixtureFeed();
		api.AddRelease(Rolling, MakeManifest(Rolling));
		var next = new Release(50, Latest, 114, new string('d', 40));
		byte[] manifest = MakeManifest(next);
		api.Respond($"releases/assets/{Rolling.AssetId(2)}", () => {
			api.AddRelease(next, manifest);
			api.Ref(Latest, "commit", next.Commit);
			return new HttpResponseMessage(HttpStatusCode.Gone);
		});

		var catalog = await api.Feed.ReadAsync(DesktopUpdateChannel.Latest, Windows, CancellationToken.None);

		Assert.Empty(catalog.Offers.Stable);
		Assert.Empty(catalog.History);
		Assert.Equal(next.Build, catalog.Offers.Latest);
		Assert.Same(catalog.Head, await api.Feed.ResolveAsync(catalog, next.Build, CancellationToken.None));
		Assert.Equal(next.Id, catalog.Head.ReleaseId);
		Assert.Equal(next.AssetId(4), catalog.Head.Archive.AssetId);
		Assert.Equal(manifest, catalog.Head.Evidence.Manifest.ToArray());
		Assert.Equal(new[] { $"releases/tags/{Latest}", $"releases/assets/{Rolling.AssetId(1)}", $"releases/assets/{Rolling.AssetId(2)}",
			$"releases/tags/{Latest}", $"releases/assets/{next.AssetId(1)}", $"releases/assets/{next.AssetId(2)}", $"git/ref/tags/{Latest}",
			$"releases/tags/{Latest}" }, api.Requests);
		Assert.Equal(1, api.Verifications);
	}

	[Fact]
	public async Task RediscoversLatestWhenTheSameSourceIsPublishedAsANewBuild() {
		using var api = new FixtureFeed();
		api.AddRelease(Rolling, MakeManifest(Rolling));
		var next = Rolling with { Id = 50, Build = 114 };
		api.Respond($"git/ref/tags/{Latest}", () => {
			api.AddRelease(next, MakeManifest(next));
			api.Ref(Latest, "commit", next.Commit);
			return api.ResponseFor($"git/ref/tags/{Latest}");
		});

		var catalog = await api.Feed.ReadAsync(DesktopUpdateChannel.Latest, Linux, CancellationToken.None);

		Assert.Equal(next.Id, catalog.Head.ReleaseId);
		Assert.Equal(next.Build, catalog.Head.Identity.Build);
		Assert.Equal(next.AssetId(3), catalog.Head.Archive.AssetId);
		Assert.Equal(2, api.Verifications);
	}

	[Fact]
	public async Task RejectsAPublishedLatestReleaseWithoutProof() {
		using var api = new FixtureFeed();
		api.AddRelease(Rolling, MakeManifest(Rolling), null, FixtureFeed.ArchiveBytes);

		var error = await Assert.ThrowsAsync<InvalidDataException>(() => api.Feed.ReadAsync(DesktopUpdateChannel.Latest, Linux, CancellationToken.None));
		Assert.Contains(Proof, error.Message, StringComparison.Ordinal);
		Assert.DoesNotContain($"releases/assets/{Rolling.AssetId(1)}", api.Requests);
		Assert.Equal(0, api.Verifications);
	}

	[Fact]
	public async Task RejectsAManifestWithoutTheRequestedPlatformEvenWhenTheReleaseHasItsAsset() {
		using var api = new FixtureFeed();
		api.AddRelease(Rolling, MakeManifest(Rolling, null, [Windows, Mac]));

		var error = await Assert.ThrowsAsync<InvalidDataException>(() => api.Feed.ReadAsync(DesktopUpdateChannel.Latest, Linux, CancellationToken.None));
		Assert.Contains("no archive for linux-x64", error.Message, StringComparison.Ordinal);
		Assert.Equal(1, api.Verifications);
	}

	[Fact]
	public async Task RejectsAProofFromAnotherReleaseEvenIfTheAssetDigestMatches() {
		using var api = new FixtureFeed();
		api.AddRelease(Rolling, MakeManifest(Rolling), SHA256.HashData(MakeManifest(Rolling with { Build = 111 })), FixtureFeed.ArchiveBytes);

		var error = await Assert.ThrowsAsync<InvalidDataException>(() => api.Feed.ReadAsync(DesktopUpdateChannel.Latest, Mac, CancellationToken.None));
		Assert.Contains("does not match the manifest bytes", error.Message, StringComparison.Ordinal);
	}

	[Fact]
	public async Task RejectsAReleaseAssetThatDisagreesWithTheSignedArchiveEntry() {
		using var api = new FixtureFeed();
		byte[] manifest = MakeManifest(Rolling);
		api.AddRelease(Rolling, manifest, SHA256.HashData(manifest), [0, 1, 2]);

		var error = await Assert.ThrowsAsync<InvalidDataException>(() => api.Feed.ReadAsync(DesktopUpdateChannel.Latest, Mac, CancellationToken.None));
		Assert.Contains("does not match the verified desktop manifest", error.Message, StringComparison.Ordinal);
	}

	private static byte[] AddStableHistory(FixtureFeed api) {
		api.AddVersion(Older, predecessor: null);
		api.AddVersion(Head, Older.TagSha);
		api.Ref("stable", "tag", Head.TagSha);
		byte[] older = MakeManifest(Older, history: []);
		api.AddRelease(Older, older);
		api.AddRelease(Head, MakeManifest(Head, [new DesktopHistoryEntry(Older.Tag, Older.Build, Hash(older))]));
		return older;
	}

	private static byte[] MakeManifest(Release release) => MakeManifest(release, null);

	private static byte[] MakeManifest(Release release, DesktopHistoryEntry[]? history) => MakeManifest(release, history, [Linux, Windows, Mac]);

	private static byte[] MakeManifest(Release release, DesktopHistoryEntry[]? history, IReadOnlyList<string> platforms) {
		var document = new Dictionary<string, object> {
			["channel"] = release.Tag == Latest ? "latest" : "stable",
			["version"] = release.Version,
			["build"] = release.Build,
			["commit"] = release.Commit,
			["platforms"] = platforms.Select(platform => new {
				platform,
				asset = Name(platform),
				size = FixtureFeed.ArchiveBytes.Length,
				sha256 = Hash(FixtureFeed.ArchiveBytes),
			}),
		};
		if (history is not null) {
			document["history"] = history.Select(entry => new { tag = entry.Tag, build = entry.Build, sha256 = entry.Sha256 });
		}
		return JsonSerializer.SerializeToUtf8Bytes(document);
	}

	private static string Name(string platform) => $"weavie-{platform}.{(platform == Linux ? "tar.gz" : "zip")}";
	private static string Hash(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

	private sealed record Release(long Id, string Tag, int Build, string Commit) {
		internal string Version => Tag == Latest ? "0.6.2" : Tag[1..];
		internal string TagSha => Id.ToString("x40", System.Globalization.CultureInfo.InvariantCulture);
		internal long AssetId(int offset) => Id * 10 + offset;
	}

	private sealed class FixtureFeed : HttpMessageHandler {
		internal static readonly byte[] ArchiveBytes = [3, 9, 4];
		private const string RepoPath = "/repos/Kapps/weavie/";
		private readonly Dictionary<string, Func<HttpResponseMessage>> _routes = [];
		private readonly HttpClient _client;
		internal List<string> Requests { get; } = [];
		internal DesktopReleaseFeed Feed { get; }
		internal int Verifications { get; private set; }
		internal DesktopArchiveStore Archives(string directory) => new(directory, _client);

		internal FixtureFeed() {
			_client = new HttpClient(this, disposeHandler: false);
			Feed = new DesktopReleaseFeed(_client, VerifyFixtureAsync);
		}

		internal void Respond(string path, Func<HttpResponseMessage> response) => _routes[path] = response;

		internal HttpResponseMessage ResponseFor(string path) {
			Assert.True(_routes.TryGetValue(path, out var response), $"Unexpected feed request {path}");
			return response();
		}

		internal void Ref(string tag, string type, string sha) =>
			Json($"git/ref/tags/{tag}", new { @ref = $"refs/tags/{tag}", @object = new { type, sha } });

		internal void AddVersion(Release release, string? predecessor) {
			var message = new {
				channel = "stable",
				version = release.Version,
				build = release.Build,
				commit = release.Commit,
				stablePredecessor = predecessor,
				automatic = false
			};
			Json($"git/tags/{release.TagSha}", new {
				sha = release.TagSha,
				tag = release.Tag,
				message = JsonSerializer.Serialize(message),
				@object = new { type = "commit", sha = release.Commit }
			});
			Ref(release.Tag, "tag", release.TagSha);
		}

		internal void AddRelease(Release release, byte[] manifest) => AddRelease(release, manifest, SHA256.HashData(manifest), ArchiveBytes);

		internal void AddRelease(Release release, byte[] manifest, byte[]? proof, byte[] archiveBytes) {
			List<object> assets = [Asset(release.AssetId(1), Manifest, manifest)];
			if (proof is not null) {
				assets.Add(Asset(release.AssetId(2), Proof, proof));
			}
			assets.AddRange([Asset(release.AssetId(3), Name(Linux), archiveBytes),
				Asset(release.AssetId(4), Name(Windows), archiveBytes), Asset(release.AssetId(5), Name(Mac), archiveBytes)]);
			Json($"releases/tags/{release.Tag}", new { id = release.Id, tag_name = release.Tag, draft = false, prerelease = release.Tag == Latest, assets });
		}

		private object Asset(long id, string name, byte[] bytes) {
			Respond($"releases/assets/{id}", () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) });
			return new {
				id,
				name,
				size = bytes.Length,
				state = "uploaded",
				digest = $"sha256:{Hash(bytes)}",
				browser_download_url = $"https://github.com/Kapps/weavie/releases/download/{Latest}/{name}"
			};
		}

		private void Json<T>(string path, T content) => Respond(path, () => new HttpResponseMessage(HttpStatusCode.OK) {
			Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(content)),
		});

		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) {
			cancellationToken.ThrowIfCancellationRequested();
			Assert.Equal(HttpMethod.Get, request.Method);
			Assert.Null(request.Headers.Authorization);
			Assert.NotEmpty(request.Headers.UserAgent);
			var uri = Assert.IsType<Uri>(request.RequestUri);
			Assert.Equal("https", uri.Scheme);
			Assert.Equal("api.github.com", uri.Host);
			Assert.StartsWith(RepoPath, uri.AbsolutePath, StringComparison.Ordinal);
			string path = uri.AbsolutePath[RepoPath.Length..];
			Assert.Equal(path.StartsWith("releases/assets/", StringComparison.Ordinal) ? "application/octet-stream" : "application/vnd.github+json",
				Assert.Single(request.Headers.Accept).MediaType);
			Requests.Add(path);
			return Task.FromResult(ResponseFor(path));
		}

		private async Task VerifyFixtureAsync(ReadOnlyMemory<byte> manifest, Stream proof, CancellationToken cancellationToken) {
			Verifications++;
			using var actual = new MemoryStream();
			await proof.CopyToAsync(actual, cancellationToken);
			if (!actual.ToArray().AsSpan().SequenceEqual(SHA256.HashData(manifest.Span))) {
				throw new InvalidDataException("Fixture proof does not match the manifest bytes.");
			}
		}

		protected override void Dispose(bool disposing) {
			if (disposing) {
				_client.Dispose();
			}
			base.Dispose(disposing);
		}
	}
}
