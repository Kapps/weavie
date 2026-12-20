using System.Net;
using System.Security.Cryptography;
using Weavie.Hosting.Desktop;
using Xunit;

namespace Weavie.Hosting.Tests;

public sealed class DesktopArchiveStoreTests {
	private static readonly byte[] ArchiveBytes = [1, 4, 9, 16, 25];
	private static readonly DesktopReleaseCandidate Release = new(17,
		new DesktopPackageIdentity("stable", "1.2.3", 106, "linux-x64", new string('a', 40)),
		new DesktopReleaseArchive(161, "weavie-linux-x64.tar.gz", ArchiveBytes.Length, Convert.ToHexStringLower(SHA256.HashData(ArchiveBytes))),
		new DesktopReleaseEvidence(new byte[] { 1 }, new byte[] { 2 }, (_, _, _) => Task.CompletedTask));

	[Fact]
	public async Task RevalidatesAcrossLaunchesAndRepairsASameLengthCorruptionFromThePinnedAsset() {
		using var temp = new TempDirectory("desktop-archive-cache");
		string directory = temp.Combine("archives");
		using var handler = new ArchiveResponse(() => new ByteArrayContent(ArchiveBytes));
		using var http = new HttpClient(handler);
		using var downloaded = await new DesktopArchiveStore(directory, http).GetAsync(Release, CancellationToken.None);
		Assert.Equal(ArchiveBytes, File.ReadAllBytes(downloaded.Path));
		Assert.Same(Release, downloaded.Release);
		Assert.Equal(1, handler.Requests);
		if (!OperatingSystem.IsWindows()) {
			Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(directory));
			Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(downloaded.Path));
		}

		var nextLaunch = new DesktopArchiveStore(directory, http);
		using (var reused = await nextLaunch.GetAsync(Release, CancellationToken.None)) {
			Assert.Equal(downloaded.Path, reused.Path);
		}
		Assert.Equal(1, handler.Requests);

		downloaded.Dispose();
		File.WriteAllBytes(downloaded.Path, [1, 4, 9, 16, 0]);
		using var repaired = await nextLaunch.GetAsync(Release, CancellationToken.None);
		Assert.Equal(2, handler.Requests);
		Assert.Equal(downloaded.Path, repaired.Path);
		Assert.Equal(ArchiveBytes, File.ReadAllBytes(repaired.Path));
		Assert.Equal(repaired.Path, Assert.Single(Directory.GetFiles(directory)));
	}

	[Fact]
	public async Task PruningPreservesCrossStoreLeasesAndRemovesOnlyUnleasedCacheFiles() {
		using var temp = new TempDirectory("desktop-cache-prune");
		string directory = temp.CreateDirectory("archives");
		string stalePart = Path.Combine(directory, $"{Guid.NewGuid():N}.part");
		string staleArchive = Path.Combine(directory, $"{new string('f', 64)}.archive");
		string foreign = Path.Combine(directory, "important.archive");
		string activePart = Path.Combine(directory, $"{Guid.NewGuid():N}.part");
		using var transfer = new FileStream(activePart, FileMode.CreateNew, FileAccess.Write, FileShare.None);
		File.WriteAllText(stalePart, "incomplete");
		File.WriteAllText(staleArchive, "obsolete");
		File.WriteAllText(foreign, "preserve");
		using var client = new HttpClient(new ArchiveResponse(() => new ByteArrayContent(ArchiveBytes)));
		using var accepted = await new DesktopArchiveStore(directory, client).GetAsync(Release, CancellationToken.None);
		using var frozen = accepted.Retain();
		accepted.Dispose();
		var other = new DesktopArchiveCache(directory);
		other.Prune();

		Assert.True(File.Exists(accepted.Path));
		Assert.True(File.Exists(activePart));
		Assert.False(File.Exists(stalePart));
		Assert.False(File.Exists(staleArchive));
		Assert.Equal("preserve", File.ReadAllText(foreign));
		frozen.Dispose();
		transfer.Dispose();
		other.Prune();
		Assert.Equal(foreign, Assert.Single(Directory.GetFiles(directory)));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task InterruptedAndCancelledTransfersRemoveOnlyTheirOwnPartialFile(bool cancel) {
		using var temp = new TempDirectory("desktop-archive-interrupt");
		string directory = temp.CreateDirectory("archives");
		string unrelated = Path.Combine(directory, "unrelated.part");
		File.WriteAllText(unrelated, "keep");
		var stream = new InterruptedStream();
		using var handler = new ArchiveResponse(() => new StreamContent(stream));
		using var http = new HttpClient(handler);
		using var cancellation = new CancellationTokenSource();
		var transfer = new DesktopArchiveStore(directory, http).GetAsync(Release, cancellation.Token);
		await stream.Waiting.Task.WaitAsync(TimeSpan.FromSeconds(5));
		Assert.Equal(2, Directory.GetFiles(directory, "*.part").Length);
		Assert.Empty(Directory.GetFiles(directory, "*.archive"));

		if (cancel) {
			await cancellation.CancelAsync();
			await Assert.ThrowsAnyAsync<OperationCanceledException>(() => transfer);
		} else {
			stream.BreakConnection();
			await Assert.ThrowsAsync<IOException>(() => transfer);
		}
		Assert.Equal(unrelated, Assert.Single(Directory.GetFiles(directory)));
		Assert.Equal("keep", File.ReadAllText(unrelated));
	}

	[Theory]
	[InlineData(4)]
	[InlineData(5)]
	[InlineData(6)]
	public async Task RejectsTruncatedChangedOrOversizedBytes(int size) {
		using var temp = new TempDirectory("desktop-archive-integrity");
		string directory = temp.Combine("archives");
		using var handler = new ArchiveResponse(() => new ByteArrayContent(new byte[size]));
		using var http = new HttpClient(handler);

		var failure = await Assert.ThrowsAsync<InvalidDataException>(() => new DesktopArchiveStore(directory, http).GetAsync(Release, CancellationToken.None));
		Assert.Contains("does not match the verified desktop manifest", failure.Message, StringComparison.Ordinal);
		Assert.Empty(Directory.GetFiles(directory));
	}

	private sealed class ArchiveResponse(Func<HttpContent> body) : HttpMessageHandler {
		internal int Requests { get; private set; }

		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) {
			cancellationToken.ThrowIfCancellationRequested();
			Requests++;
			Assert.Equal(HttpMethod.Get, request.Method);
			Assert.Equal("https://api.github.com/repos/Kapps/weavie/releases/assets/161", request.RequestUri?.AbsoluteUri);
			Assert.Equal("application/octet-stream", Assert.Single(request.Headers.Accept).MediaType);
			Assert.Null(request.Headers.Authorization);
			return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = body() });
		}
	}

	private sealed class InterruptedStream() : MemoryStream(ArchiveBytes) {
		private readonly TaskCompletionSource<int> _next = new(TaskCreationOptions.RunContinuationsAsynchronously);
		internal TaskCompletionSource Waiting { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
		public override bool CanSeek => false;

		public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken) {
			if (Position == 0) {
				return base.ReadAsync(buffer[..2], cancellationToken);
			}
			Waiting.TrySetResult();
			return new ValueTask<int>(_next.Task.WaitAsync(cancellationToken));
		}

		internal void BreakConnection() => _next.SetException(new IOException("Interrupted archive transfer."));
	}
}
