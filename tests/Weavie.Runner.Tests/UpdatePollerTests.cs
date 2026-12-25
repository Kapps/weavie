using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using Xunit;

namespace Weavie.Runner.Tests;

public sealed class UpdatePollerTests {
	[Fact]
	public void OlderBuildsAreIgnoredBeforeTheCurrentContractIsEnforced() {
		Assert.Equal(UpdateCandidateDisposition.Older,
			UpdatePoller.ClassifyCandidate(Manifest(99, RunnerIdentity.SpawnContract - 1), 100));
		Assert.Equal(UpdateCandidateDisposition.ContractMismatch,
			UpdatePoller.ClassifyCandidate(Manifest(100, RunnerIdentity.SpawnContract - 1), 100));
		Assert.Equal(UpdateCandidateDisposition.Current,
			UpdatePoller.ClassifyCandidate(Manifest(100, RunnerIdentity.SpawnContract), 100));
		Assert.Equal(UpdateCandidateDisposition.Newer,
			UpdatePoller.ClassifyCandidate(Manifest(101, RunnerIdentity.SpawnContract), 100));
	}

	[Fact]
	public async Task PollingStagesNewerBuildsWhileAnUpdateWaitsForRestart() {
		using var root = new TempDirectory("weavie-poll");
		using var stop = new CancellationTokenSource();
		var store = UpdateFixture.StoreRunning(root, 100);
		var drained = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var spawned = new List<int>();
		using var workerHttp = new HttpClient(new UpdateFixture.StubHttpHandler(request => request.RequestUri!.AbsolutePath switch {
			"/control/drain" => UpdateFixture.Drained(drained),
			"/control/status" => UpdateFixture.Status(spawned[^1]),
			_ => UpdateFixture.Healthy(),
		}));
		await using var workspaces = new RunnerWorkspaces(root.Combine("runner-workspaces.json"), folder => {
			var manager = UpdateFixture.Manager(folder, workerHttp);
			UpdateFixture.AttachWorker(manager, store, spawned);
			return manager;
		});
		workspaces.Open(root.CreateDirectory("weavie"));
		var published = Bundle(root, 101);
		using var feedHttp = new HttpClient(new UpdateFixture.StubHttpHandler(request =>
			request.RequestUri!.Host == "bundle.test"
				? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(published.Bytes) }
				: new HttpResponseMessage(HttpStatusCode.OK) {
					Content = new StringContent(
						$$"""{"assets":[{"name":"{{UpdatePoller.AssetName}}","browser_download_url":"https://bundle.test/{{published.Build}}","digest":"{{published.Digest}}"}]}"""),
				}));
		using var poller = new UpdatePoller(
			UpdateFixture.Options() with { UpdateChannel = UpdateChannel.Latest },
			store,
			workspaces,
			_ => { },
			feedHttp);

		// Bounded so a poll that waits on the drain fails here instead of hanging the run.
		await poller.PollOnceAsync(stop.Token).WaitAsync(TimeSpan.FromSeconds(30));
		await drained.Task;
		published = Bundle(root, 102);
		await poller.PollOnceAsync(stop.Token).WaitAsync(TimeSpan.FromSeconds(30));

		Assert.Equal(102, store.StagedBuild);
		Assert.Equal("weavie: waiting for the workspace to go quiet", poller.Snapshot().Detail);
		published = Bundle(root, 103, RunnerIdentity.SpawnContract - 1);
		await poller.PollOnceAsync(stop.Token).WaitAsync(TimeSpan.FromSeconds(30));
		Assert.Equal("error", poller.Snapshot().Phase);
		Assert.Contains("install the matching runner bundle", poller.Snapshot().Detail, StringComparison.Ordinal);
		await stop.CancelAsync();
	}

	// A release bundle tarball for <paramref name="build"/>, with the digest the release API reports for it.
	private static (int Build, byte[] Bytes, string Digest) Bundle(TempDirectory root, int build) =>
		Bundle(root, build, RunnerIdentity.SpawnContract);

	private static (int Build, byte[] Bytes, string Digest) Bundle(TempDirectory root, int build, int spawnContract) {
		string layout = root.CreateDirectory("bundles", build.ToString());
		string version = Directory.CreateDirectory(Path.Combine(layout, "versions", build.ToString(), "worker")).Parent!.FullName;
		File.WriteAllText(Path.Combine(version, "worker", "Weavie.Headless.dll"), "bin");
		File.WriteAllText(
			Path.Combine(version, "manifest.json"),
			$$"""{ "buildNumber": {{build}}, "spawnContract": {{spawnContract}} }""");
		using var tarball = new MemoryStream();
		using (var gzip = new GZipStream(tarball, CompressionMode.Compress, leaveOpen: true)) {
			TarFile.CreateFromDirectory(layout, gzip, includeBaseDirectory: false);
		}

		byte[] bytes = tarball.ToArray();
		return (build, bytes, "sha256:" + Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());
	}

	private static BundleManifest Manifest(int build, int spawnContract) =>
		new() { BuildNumber = build, SpawnContract = spawnContract };
}
