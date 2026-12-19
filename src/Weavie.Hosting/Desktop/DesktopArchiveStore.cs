using System.Security.Cryptography;
using Weavie.Core.FileSystem;

namespace Weavie.Hosting.Desktop;

/// <summary>A verified archive in private storage and the evidence needed to verify it again.</summary>
internal sealed record DesktopDownloadedArchive(DesktopReleaseCandidate Release, string Path);

/// <summary>Streams a pinned asset into an owner-only cache and publishes it only after verification.</summary>
internal sealed class DesktopArchiveStore(string directory, HttpClient http) {
	private const UnixFileMode OwnerFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;

	internal async Task<DesktopDownloadedArchive> GetAsync(DesktopReleaseCandidate release, CancellationToken cancellationToken) {
		cancellationToken.ThrowIfCancellationRequested();
		var archive = release.Archive;
		if (!DesktopReleaseManifest.IsHash(archive.Sha256, 64) || archive.Size <= 0) {
			throw new InvalidDataException("The verified desktop archive has an invalid size or digest.");
		}
		RejectLink(new DirectoryInfo(directory));
		SecureFile.CreateDirectory(directory);
		string destination = Path.Combine(directory, $"{archive.Sha256}.archive");
		var cached = new FileInfo(destination);
		RejectLink(cached);
		if (await MatchesAsync(cached, archive, cancellationToken).ConfigureAwait(false)) {
			cancellationToken.ThrowIfCancellationRequested();
			return new DesktopDownloadedArchive(release, destination);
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
		var output = new FileStream(partial, options);
		try {
			await using (output.ConfigureAwait(false)) {
				await CopyVerifiedAsync(body, output, archive, cancellationToken).ConfigureAwait(false);
			}
			cancellationToken.ThrowIfCancellationRequested();
			RejectLink(new FileInfo(destination));
			File.Move(partial, destination, overwrite: true);
			return new DesktopDownloadedArchive(release, destination);
		} finally {
			File.Delete(partial);
		}
	}

	private static async Task<bool> MatchesAsync(FileInfo cached, DesktopReleaseArchive archive, CancellationToken cancellationToken) {
		if (!cached.Exists || cached.Length != archive.Size) {
			return false;
		}
		await using var stream = new FileStream(cached.FullName, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
			bufferSize: 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
		return stream.Length == archive.Size && Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false)) == archive.Sha256;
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

	private static void RejectLink(FileSystemInfo entry) {
		if (entry.LinkTarget is not null || entry.Exists && entry.Attributes.HasFlag(FileAttributes.ReparsePoint)) {
			throw new IOException($"Desktop archive cache path '{entry.FullName}' is a filesystem link.");
		}
	}

	private static InvalidDataException InvalidArchive(DesktopReleaseArchive archive) =>
		new($"The size or SHA-256 digest of {archive.Name} does not match the verified desktop manifest.");
}
