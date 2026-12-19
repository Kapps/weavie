using System.Collections.Immutable;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Weavie.Hosting.Desktop;

/// <summary>The authenticated archive and the permanent asset ID used to request it.</summary>
internal sealed record DesktopReleaseArchive(long AssetId, string Name, long Size, string Sha256) {
	internal HttpRequestMessage CreateRequest() => DesktopReleaseFeed.CreateAssetRequest(AssetId);
}

/// <summary>The exact manifest and proof retained for later verification.</summary>
internal sealed class DesktopReleaseEvidence(ReadOnlyMemory<byte> manifest, ReadOnlyMemory<byte> proof) {
	internal ReadOnlyMemory<byte> Manifest { get; } = manifest;
	internal ReadOnlyMemory<byte> Proof { get; } = proof;
	internal string ManifestSha256 { get; } = Convert.ToHexStringLower(SHA256.HashData(manifest.Span));
}

internal sealed class DesktopLatestMovedException() : IOException("Latest moved while downloading the desktop archive.");

/// <summary>A verified offer pinned to a single GitHub release and desktop archive.</summary>
internal sealed record DesktopReleaseCandidate(long ReleaseId, DesktopPackageIdentity Identity, DesktopReleaseArchive Archive,
	DesktopReleaseEvidence Evidence);

/// <summary>A verified channel head and, for Stable, its approved archive index.</summary>
internal sealed record DesktopReleaseCatalog(DesktopUpdateChannel Channel, DesktopReleaseCandidate Head,
	ImmutableArray<DesktopHistoryEntry> History) {
	internal DesktopUpdateOffers Offers => Channel == DesktopUpdateChannel.Latest
		? new DesktopUpdateOffers([], Head.Identity.Build)
		: new DesktopUpdateOffers([.. History.Select(entry => entry.Build), Head.Identity.Build], null);
}

internal sealed record GitHubDesktopRelease(long Id, [property: JsonPropertyName("tag_name")] string Tag, bool Draft, bool Prerelease,
	GitHubDesktopAsset?[] Assets);

internal sealed record GitHubDesktopAsset(long Id, string Name, string State, long Size, string? Digest);

internal sealed record GitHubDesktopObject(string Type, string Sha);

internal sealed record GitHubDesktopRef(string Ref, GitHubDesktopObject Object);

internal sealed record GitHubDesktopTag(string Sha, string Tag, GitHubDesktopObject Object, string Message);

internal sealed record DesktopStablePlan(string Channel, string Version, int Build, string Commit) {
	public JsonElement StablePredecessor { get; init; }
}

/// <summary>Resolves authenticated desktop offers from the public Weavie release feed.</summary>
internal sealed class DesktopReleaseFeed(HttpClient http, Func<ReadOnlyMemory<byte>, Stream, CancellationToken, Task> verify) {
	private const string Api = "https://api.github.com/repos/" + DesktopProvenanceVerifier.Repository + "/";
	private const string LatestTag = "main-latest";

	internal DesktopReleaseFeed(HttpClient http, DesktopProvenanceVerifier verifier) : this(http, verifier.VerifyAsync) { }

	/// <summary>Discovers the selected channel's head without enumerating public releases.</summary>
	internal async Task<DesktopReleaseCatalog> ReadAsync(DesktopUpdateChannel channel, string platform, CancellationToken cancellationToken) {
		if (channel == DesktopUpdateChannel.Latest) {
			return await ReadLatestAsync(platform, cancellationToken);
		}
		if (channel != DesktopUpdateChannel.Stable) {
			throw new ArgumentOutOfRangeException(nameof(channel), channel, "Unknown desktop update channel.");
		}

		string sha = await ReadRefAsync("stable", "tag", cancellationToken);
		var (tag, plan) = await ReadVersionAsync(sha, cancellationToken);
		if (await ReadRefAsync(tag, "tag", cancellationToken) != sha) {
			throw new InvalidDataException($"Stable does not point to the annotated version {tag}.");
		}
		return await ReadStableAsync(tag, plan, platform, null, cancellationToken);
	}

	/// <summary>Resolves the chosen build using only the authenticated catalog from discovery.</summary>
	internal async Task<DesktopReleaseCandidate> ResolveAsync(DesktopReleaseCatalog catalog, int build, CancellationToken cancellationToken) {
		cancellationToken.ThrowIfCancellationRequested();
		if (catalog.Head.Identity.Build == build) {
			return catalog.Head;
		}
		var entry = catalog.History.FirstOrDefault(entry => entry.Build == build)
			?? throw new InvalidDataException($"Build {build} is absent from the verified desktop release catalog.");
		string sha = await ReadRefAsync(entry.Tag, "tag", cancellationToken);
		var (tag, plan) = await ReadVersionAsync(sha, cancellationToken);
		if (tag != entry.Tag || plan.Build != entry.Build) {
			throw new InvalidDataException($"The annotated release for {entry.Tag} does not match the Stable index.");
		}
		var archive = await ReadStableAsync(tag, plan, catalog.Head.Identity.Platform, entry.Sha256, cancellationToken);
		return archive.Head;
	}

	internal async Task<DesktopDownloadedArchive> DownloadAsync(DesktopReleaseCatalog catalog, int build, DesktopArchiveStore archives,
		CancellationToken cancellationToken) {
		var candidate = await ResolveAsync(catalog, build, cancellationToken).ConfigureAwait(false);
		DesktopDownloadedArchive archive;
		try {
			archive = await archives.GetAsync(candidate, cancellationToken).ConfigureAwait(false);
		} catch (Exception failure) when (catalog.Channel == DesktopUpdateChannel.Latest && failure is HttpRequestException or IOException or InvalidDataException) {
			await RequireCurrentLatestAsync(catalog, cancellationToken).ConfigureAwait(false);
			throw;
		}
		await RequireCurrentLatestAsync(catalog, cancellationToken).ConfigureAwait(false);
		return archive;
	}

	private async Task RequireCurrentLatestAsync(DesktopReleaseCatalog catalog, CancellationToken cancellationToken) {
		if (catalog.Channel != DesktopUpdateChannel.Latest) {
			return;
		}
		try {
			var release = await ReadReleaseAsync(LatestTag, DesktopUpdateChannel.Latest, cancellationToken).ConfigureAwait(false);
			if (release.Id != catalog.Head.ReleaseId) {
				throw new DesktopLatestMovedException();
			}
		} catch (HttpRequestException error) when (error.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone) {
			throw new DesktopLatestMovedException();
		}
	}

	private async Task<DesktopReleaseCatalog> ReadStableAsync(string tag, DesktopStablePlan plan, string platform, string? indexedHash,
		CancellationToken cancellationToken) {
		if (plan.StablePredecessor.ValueKind == JsonValueKind.Undefined) {
			throw new InvalidDataException($"Stable release {tag} predates desktop updates.");
		}
		var release = await ReadReleaseAsync(tag, DesktopUpdateChannel.Stable, cancellationToken);
		var catalog = await ReadCatalogAsync(release, DesktopUpdateChannel.Stable, platform, indexedHash, cancellationToken);
		var identity = catalog.Head.Identity;
		if (identity.Version != plan.Version || identity.Build != plan.Build || identity.Commit != plan.Commit) {
			throw new InvalidDataException($"The desktop manifest does not match the Stable plan for {tag}.");
		}

		if (plan.StablePredecessor.ValueKind == JsonValueKind.String) {
			var (previous, previousPlan) = await ReadVersionAsync(plan.StablePredecessor.GetString()!, cancellationToken);
			if (previousPlan.StablePredecessor.ValueKind != JsonValueKind.Undefined) {
				if (catalog.History.LastOrDefault() is not { } last || last.Tag != previous || last.Build != previousPlan.Build) {
					throw new InvalidDataException($"The Stable history does not end at its promoted predecessor {previous}.");
				}
				return catalog;
			}
		}
		if (!catalog.History.IsEmpty) {
			throw new InvalidDataException($"The first desktop update release {tag} has an unexpected Stable history.");
		}
		return catalog;
	}

	private async Task<DesktopReleaseCatalog> ReadLatestAsync(string platform, CancellationToken cancellationToken) {
		var release = await ReadReleaseAsync(LatestTag, DesktopUpdateChannel.Latest, cancellationToken);
		try {
			return await ReadLatestSnapshotAsync(release, platform, cancellationToken);
		} catch (Exception error) when (error is InvalidDataException or HttpRequestException { StatusCode: HttpStatusCode.NotFound or HttpStatusCode.Gone }) {
			var current = await ReadReleaseAsync(LatestTag, DesktopUpdateChannel.Latest, cancellationToken);
			if (current.Id == release.Id) {
				throw;
			}
			return await ReadLatestSnapshotAsync(current, platform, cancellationToken);
		}
	}

	private async Task<DesktopReleaseCatalog> ReadLatestSnapshotAsync(GitHubDesktopRelease release, string platform,
		CancellationToken cancellationToken) {
		var catalog = await ReadCatalogAsync(release, DesktopUpdateChannel.Latest, platform, null, cancellationToken);
		string commit = await ReadRefAsync(LatestTag, "commit", cancellationToken);
		if (commit != catalog.Head.Identity.Commit) {
			throw new InvalidDataException("The Latest desktop manifest does not match the rolling release source.");
		}
		if ((await ReadReleaseAsync(LatestTag, DesktopUpdateChannel.Latest, cancellationToken)).Id != release.Id) {
			throw new InvalidDataException("Latest moved while checking its desktop assets.");
		}
		return catalog;
	}

	private async Task<DesktopReleaseCatalog> ReadCatalogAsync(GitHubDesktopRelease release, DesktopUpdateChannel channel, string platform,
		string? indexedHash, CancellationToken cancellationToken) {
		var manifestAsset = FindAsset(release, DesktopReleaseManifest.FileName);
		var proofAsset = FindAsset(release, DesktopReleaseManifest.ProofName);
		if (indexedHash is not null && manifestAsset.Digest != $"sha256:{indexedHash}") {
			throw new InvalidDataException($"The manifest for {release.Tag} does not match its digest in the Stable index.");
		}
		byte[] manifestBytes = await ReadAssetAsync(manifestAsset, cancellationToken);
		byte[] proof = await ReadAssetAsync(proofAsset, cancellationToken);
		using var proofStream = new MemoryStream(proof, writable: false);
		await verify(manifestBytes, proofStream, cancellationToken);
		var manifest = DesktopReleaseManifest.Read(manifestBytes, channel);
		var archive = manifest.ForPlatform(platform);
		var asset = FindAsset(release, archive.Asset);
		if (asset.Size != archive.Size || asset.Digest != $"sha256:{archive.Sha256}") {
			throw new InvalidDataException($"Release asset {asset.Name} does not match the verified desktop manifest.");
		}

		return new DesktopReleaseCatalog(channel, new DesktopReleaseCandidate(release.Id,
			new DesktopPackageIdentity(manifest.Channel, manifest.Version, manifest.Build, platform, manifest.Commit),
			new DesktopReleaseArchive(asset.Id, asset.Name, archive.Size, archive.Sha256), new DesktopReleaseEvidence(manifestBytes, proof)),
			manifest.ReadHistory());
	}

	private async Task<(string Tag, DesktopStablePlan Plan)> ReadVersionAsync(string sha, CancellationToken cancellationToken) {
		if (!DesktopReleaseManifest.IsHash(sha, 40)) {
			throw new InvalidDataException("The Stable version reference is not a full Git object ID.");
		}
		var tag = await ReadJsonAsync($"git/tags/{sha}", DesktopReleaseJson.Default.GitHubDesktopTag, cancellationToken);
		var plan = JsonSerializer.Deserialize(tag.Message, DesktopReleaseJson.Default.DesktopStablePlan);
		if (tag.Sha != sha || tag.Object.Type != "commit" || plan is null || plan.Channel != "stable" || plan.Build <= 0
			|| !DesktopReleaseManifest.IsHash(plan.Commit, 40) || tag.Object.Sha != plan.Commit || tag.Tag != $"v{plan.Version}"
			|| !DesktopReleaseManifest.TryParseTag(tag.Tag, out _)
			|| plan.StablePredecessor.ValueKind is not (JsonValueKind.String or JsonValueKind.Null or JsonValueKind.Undefined)) {
			throw new InvalidDataException($"Invalid annotated Stable version {tag.Tag}.");
		}
		return (tag.Tag, plan);
	}

	private async Task<string> ReadRefAsync(string name, string type, CancellationToken cancellationToken) {
		var reference = await ReadJsonAsync($"git/ref/tags/{name}", DesktopReleaseJson.Default.GitHubDesktopRef, cancellationToken);
		if (reference.Ref != $"refs/tags/{name}" || reference.Object.Type != type || !DesktopReleaseManifest.IsHash(reference.Object.Sha, 40)) {
			throw new InvalidDataException($"Unexpected desktop release reference {name}.");
		}
		return reference.Object.Sha;
	}

	private async Task<GitHubDesktopRelease> ReadReleaseAsync(string tag, DesktopUpdateChannel channel, CancellationToken cancellationToken) {
		var release = await ReadJsonAsync($"releases/tags/{tag}", DesktopReleaseJson.Default.GitHubDesktopRelease, cancellationToken);
		if (release.Id <= 0 || release.Tag != tag || release.Draft || release.Prerelease != (channel == DesktopUpdateChannel.Latest)) {
			throw new InvalidDataException($"Unexpected release for the {channel} desktop tag {tag}.");
		}
		HashSet<long> ids = [];
		HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
		foreach (var asset in release.Assets) {
			if (asset is null || asset.Id <= 0 || !ids.Add(asset.Id) || !names.Add(asset.Name)) {
				throw new InvalidDataException($"Release {tag} contains ambiguous asset identities.");
			}
		}
		return release;
	}

	private static GitHubDesktopAsset FindAsset(GitHubDesktopRelease release, string name) {
		var asset = release.Assets.FirstOrDefault(asset => asset?.Name == name);
		if (asset is null || asset.State != "uploaded" || asset.Size <= 0
			|| asset.Digest is null || !asset.Digest.StartsWith("sha256:", StringComparison.Ordinal)
			|| !DesktopReleaseManifest.IsHash(asset.Digest[7..], 64)) {
			throw new InvalidDataException($"Release {release.Tag} is missing an uploaded {name} with a valid digest and size.");
		}
		return asset;
	}

	private async Task<byte[]> ReadAssetAsync(GitHubDesktopAsset asset, CancellationToken cancellationToken) {
		using var request = CreateAssetRequest(asset.Id);
		using var response = await SendAsync(request, cancellationToken);
		await response.Content.LoadIntoBufferAsync(asset.Size, cancellationToken);
		byte[] bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);
		if (bytes.LongLength != asset.Size || asset.Digest != $"sha256:{Convert.ToHexStringLower(SHA256.HashData(bytes))}") {
			throw new InvalidDataException($"Downloaded release asset {asset.Name} has an unexpected size or digest.");
		}
		return bytes;
	}

	private async Task<T> ReadJsonAsync<T>(string path, JsonTypeInfo<T> type,
		CancellationToken cancellationToken) {
		using var request = CreateRequest(path, "application/vnd.github+json");
		request.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { NoCache = true };
		using var response = await SendAsync(request, cancellationToken);
		using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
		return await JsonSerializer.DeserializeAsync(stream, type, cancellationToken)
			?? throw new InvalidDataException($"GitHub returned no release data for {path}.");
	}

	private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) {
		var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
		if (!response.IsSuccessStatusCode) {
			var status = response.StatusCode;
			response.Dispose();
			throw new HttpRequestException($"GitHub returned HTTP {(int)status} for {request.RequestUri?.AbsolutePath}.", null, status);
		}
		return response;
	}

	internal static HttpRequestMessage CreateAssetRequest(long id) => CreateRequest($"releases/assets/{id}", "application/octet-stream");

	private static HttpRequestMessage CreateRequest(string path, string mediaType) {
		var request = new HttpRequestMessage(HttpMethod.Get, Api + path);
		request.Headers.UserAgent.ParseAdd("Weavie");
		request.Headers.Accept.ParseAdd(mediaType);
		return request;
	}
}
