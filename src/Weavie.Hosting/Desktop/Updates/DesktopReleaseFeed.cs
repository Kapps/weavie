using System.Net.Http.Json;
using System.Security.Cryptography;
using Sigstore;
using Weavie.Core.Configuration;

namespace Weavie.Hosting.Desktop.Updates;

/// <summary>A published desktop build, as its signed plan describes it.</summary>
internal sealed record DesktopRelease(string Version, int Build, string Sha256, Uri Archive) {
	/// <summary>The build as the page shows it.</summary>
	public UpdateBuild Name => new(Version, Build);

	/// <summary>Whether <paramref name="archive"/> is the one the signed statement names.</summary>
	public bool Matches(Stream archive) => Convert.ToHexStringLower(SHA256.HashData(archive)) == Sha256;
}

/// <summary>Finds and downloads this platform's builds from Weavie's GitHub releases.</summary>
internal sealed class DesktopReleaseFeed(
	HttpClient http, string repositoryApi, string archivePrefix, Func<SigstoreBundle, string, CancellationToken, Task> verify) {
	private const string AttestationName = "weavie-attestation.json";
	private const int PageSize = 100;
	private const long MaxArchiveBytes = 1L << 30;
	private static readonly TimeSpan StallLimit = TimeSpan.FromMinutes(1);

	// By attestation asset: a republished release gets new assets.
	private readonly Dictionary<long, (ReleasePlan Plan, string Sha256)> _attested = [];

	/// <summary>
	/// The channel's newest build above <paramref name="installed"/> and up to <paramref name="ceiling"/>, and the
	/// newest one the ceiling holds back.
	/// </summary>
	public async Task<(DesktopRelease? Newest, DesktopRelease? Held)> FindAsync(string channel, int installed, int ceiling, CancellationToken ct) {
		DesktopRelease? held = null;
		foreach (var listed in await ListAsync(channel, ct).ConfigureAwait(false)) {
			// The first release without a signed plan, or not newer than this one, ends the search: the list only gets older.
			var release = await ReadAsync(listed, channel, ct).ConfigureAwait(false);
			if (release is null || release.Build <= installed) {
				break;
			}

			if (release.Build <= ceiling) {
				return (release, held);
			}

			held ??= release;
		}

		return (null, held);
	}

	/// <summary>Downloads the release's archive to <paramref name="path"/>, which appears only once it matches the signed digest.</summary>
	public async Task DownloadAsync(DesktopRelease release, string path, CancellationToken ct) {
		string partial = $"{path}.{Environment.ProcessId}";
		using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
		try {
			using var response = await http.GetAsync(release.Archive, HttpCompletionOption.ResponseHeadersRead, stall.Token).ConfigureAwait(false);
			response.EnsureSuccessStatusCode();
			await using var source = await response.Content.ReadAsStreamAsync(stall.Token).ConfigureAwait(false);
			await using var file = File.Create(partial);
			byte[] buffer = new byte[1 << 16];
			int read;
			do {
				stall.CancelAfter(StallLimit);
				read = await source.ReadAsync(buffer, stall.Token).ConfigureAwait(false);
				await file.WriteAsync(buffer.AsMemory(0, read), stall.Token).ConfigureAwait(false);
				if (file.Length > MaxArchiveBytes) {
					throw new InvalidDataException("The download is larger than any Weavie release.");
				}
			} while (read > 0);
			file.Position = 0;
			if (!release.Matches(file)) {
				throw new InvalidDataException("The download doesn't match the signed release.");
			}

			await file.DisposeAsync().ConfigureAwait(false);
			File.Move(partial, path, overwrite: true);
		} catch (OperationCanceledException) when (!ct.IsCancellationRequested) {
			throw new IOException("The download stopped responding.");
		} finally {
			File.Delete(partial);
		}
	}

	private async Task<IReadOnlyList<GitHubRelease>> ListAsync(string channel, CancellationToken ct) {
		if (channel == UpdateSettings.Latest) {
			return [(await http.GetFromJsonAsync($"{repositoryApi}/releases/tags/main-latest", ReleaseJson.Default.GitHubRelease, ct).ConfigureAwait(false))!];
		}

		List<GitHubRelease> releases = [];
		IReadOnlyList<GitHubRelease> page;
		int number = 1;
		do {
			page = (await http.GetFromJsonAsync(
				$"{repositoryApi}/releases?per_page={PageSize}&page={number++}", ReleaseJson.Default.IReadOnlyListGitHubRelease, ct).ConfigureAwait(false))!;
			releases.AddRange(page);
		} while (page.Count == PageSize);

		return [.. releases
			.Where(release => release is { Draft: false, Prerelease: false } && StableVersion(release.TagName) is not null)
			.OrderByDescending(release => StableVersion(release.TagName))];
	}

	private async Task<DesktopRelease?> ReadAsync(GitHubRelease listed, string channel, CancellationToken ct) {
		if (listed.Assets.FirstOrDefault(asset => asset.Name == AttestationName) is not { } attestation) {
			// The stable releases from before Weavie could update itself have none. The rolling one always does.
			return channel == UpdateSettings.Stable ? null : throw new InvalidDataException($"Release {listed.TagName} isn't signed.");
		}

		if (!_attested.TryGetValue(attestation.Id, out var signed)) {
			string json = await http.GetStringAsync(attestation.BrowserDownloadUrl, ct).ConfigureAwait(false);
			signed = _attested[attestation.Id] = await ReleaseAttestation.ReadAsync(json, archivePrefix, verify, ct).ConfigureAwait(false);
		}

		var (plan, sha256) = signed;
		if (plan.Channel != channel || (channel == UpdateSettings.Stable && listed.TagName != $"v{plan.Version}")) {
			throw new InvalidDataException($"Release {listed.TagName} carries the signed plan of {plan.Channel} {plan.Version}.");
		}

		var archive = listed.Assets.Single(asset => asset.Name.StartsWith(archivePrefix, StringComparison.Ordinal));
		return new DesktopRelease(plan.Version, plan.Build, sha256, archive.BrowserDownloadUrl);
	}

	private static Version? StableVersion(string tag) =>
		tag.StartsWith('v') && Version.TryParse(tag[1..], out var version) && version is { Build: >= 0, Revision: < 0 } ? version : null;
}
