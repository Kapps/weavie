using System.Security.Cryptography;
using Weavie.Core.FileSystem;

namespace Weavie.Hosting.Desktop;

/// <summary>Streams a pinned asset into an owner-only cache and publishes it only after verification.</summary>
internal sealed class DesktopArchiveStore(string directory, HttpClient http) {
	private const UnixFileMode OwnerFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;
	private readonly DesktopArchiveCache _cache = new(directory);

	internal async Task<DesktopDownloadedArchive> GetAsync(DesktopReleaseCandidate release, CancellationToken cancellationToken) {
		cancellationToken.ThrowIfCancellationRequested();
		var archive = release.Archive;
		if (!DesktopReleaseManifest.IsHash(archive.Sha256, 64) || archive.Size <= 0) {
			throw new InvalidDataException("The verified desktop archive has an invalid size or digest.");
		}
		DesktopArchiveCache.RejectLink(new DirectoryInfo(directory));
		SecureFile.CreateDirectory(directory);
		string destination = Path.Combine(directory, $"{archive.Sha256}.archive");
		if (await OpenVerifiedAsync(destination, release, cancellationToken).ConfigureAwait(false) is { } cached) {
			return cached;
		}

		string partial = Path.Combine(directory, $"{Guid.NewGuid():N}.part");
		using var request = archive.CreateRequest();
		using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
		response.EnsureSuccessStatusCode();
		if (response.Content.Headers.ContentLength is long length && length != archive.Size) {
			throw InvalidArchive(archive);
		}

		var options = new FileStreamOptions {
			Mode = FileMode.CreateNew,
			Access = FileAccess.Write,
			Options = FileOptions.Asynchronous | FileOptions.SequentialScan,
		};
		if (!OperatingSystem.IsWindows()) {
			options.UnixCreateMode = OwnerFile;
		}
		await using var body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
		await using var output = _cache.OpenPartial(partial, options);
		try {
			await CopyVerifiedAsync(body, output, archive, cancellationToken).ConfigureAwait(false);
			cancellationToken.ThrowIfCancellationRequested();
			return await RetainVerifiedAsync(_cache.Publish(output, destination), release, cancellationToken).ConfigureAwait(false)
				?? throw InvalidArchive(archive);
		} finally {
			await output.DisposeAsync().ConfigureAwait(false);
			_cache.DiscardPartial(partial);
		}
	}

	private Task<DesktopDownloadedArchive?> OpenVerifiedAsync(string path, DesktopReleaseCandidate release, CancellationToken ct) =>
		_cache.Open(path) is { } stream ? RetainVerifiedAsync(stream, release, ct) : Task.FromResult<DesktopDownloadedArchive?>(null);

	private async Task<DesktopDownloadedArchive?> RetainVerifiedAsync(FileStream stream, DesktopReleaseCandidate release, CancellationToken ct) {
		bool retained = false;
		try {
			var archive = release.Archive;
			if (stream.Length != archive.Size || Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false)) != archive.Sha256) {
				return null;
			}
			ct.ThrowIfCancellationRequested();
			_cache.Prune();
			retained = true;
			return new DesktopDownloadedArchive(release, stream);
		} finally {
			if (!retained) {
				await stream.DisposeAsync().ConfigureAwait(false);
			}
		}
	}

	private static async Task CopyVerifiedAsync(Stream body, Stream output, DesktopReleaseArchive archive, CancellationToken cancellationToken) {
		using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
		byte[] buffer = new byte[65536];
		long remaining = archive.Size;
		int count;
		while ((count = await body.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0) {
			if (count > remaining) {
				throw InvalidArchive(archive);
			}
			remaining -= count;
			digest.AppendData(buffer.AsSpan(0, count));
			await output.WriteAsync(buffer.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
		}
		if (remaining != 0 || Convert.ToHexStringLower(digest.GetHashAndReset()) != archive.Sha256) {
			throw InvalidArchive(archive);
		}
		await output.FlushAsync(cancellationToken).ConfigureAwait(false);
	}

	private static InvalidDataException InvalidArchive(DesktopReleaseArchive archive) =>
		new($"The size or SHA-256 digest of {archive.Name} does not match the verified desktop manifest.");
}
