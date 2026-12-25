using System.Net;
using Weavie.Core.Processes;

namespace Weavie.Runner.Tests;

// A runner update scenario: a version store, a fake supervised worker, and canned worker control replies.
internal static class UpdateFixture {
	internal static RunnerOptions Options() => new() {
		HeadlessPath = "headless",
		RunnerToken = "runner",
	};

	internal static HeadlessLauncher Launcher() => new(() => "headless", () => "http://127.0.0.1:8800", log: null);

	internal static BackendManager Manager(HttpClient http) => Manager(Path.GetTempPath(), http);

	internal static BackendManager Manager(string? workspace, HttpClient http) => new(Options(), workspace, Launcher(), http);

	// A store whose confirmed build <paramref name="build"/> is the one the worker runs before the update.
	internal static VersionStore StoreRunning(TempDirectory root, int build) {
		var store = VersionStore.OpenAt(root.Path, _ => { });
		StageBuild(store, root, build);
		store.MarkConfirmedGood(build);
		return store;
	}

	internal static void StageBuild(VersionStore store, TempDirectory root, int build) {
		var (manifest, dir) = Extracted(root, build);
		store.Stage(manifest, dir, $"sha256:{build}");
	}

	internal static Task StageBuildAsync(VersionStore store, TempDirectory root, int build) {
		var (manifest, dir) = Extracted(root, build);
		return store.StageAsync(manifest, dir, $"sha256:{build}", CancellationToken.None);
	}

	private static (BundleManifest Manifest, string Dir) Extracted(TempDirectory root, int build) {
		string worker = root.CreateDirectory("extracted", build.ToString(), "worker");
		string version = Path.GetDirectoryName(worker)!;
		File.WriteAllText(Path.Combine(worker, "Weavie.Headless.dll"), "bin");
		File.WriteAllText(
			Path.Combine(version, "manifest.json"),
			$$"""{ "buildNumber": {{build}}, "spawnContract": {{RunnerIdentity.SpawnContract}} }""");
		return (new BundleManifest { BuildNumber = build, SpawnContract = RunnerIdentity.SpawnContract }, version);
	}

	// Replaces the manager's worker with a supervised fake that records the staged build each launch spawns.
	internal static List<SupervisedLaunch> AttachWorker(BackendManager manager, VersionStore store, List<int> spawned) {
		var backend = manager.Ensure();
		backend.Supervisor!.Dispose();
		var launches = new List<SupervisedLaunch>();
		backend.Supervisor = new ProcessSupervisor(
			"worker",
			launch => {
				spawned.Add(store.StagedBuild!.Value);
				backend.Executable = store.ActiveWorkerPath();
				launches.Add(launch);
			},
			() => { },
			new SupervisionOptions { Policy = RestartPolicy.OnFailure, HealthyAfter = TimeSpan.Zero, MaxRestartsInWindow = 0 },
			log: null,
			clock: null);
		backend.Supervisor.Start();
		return launches;
	}

	internal static HttpResponseMessage Drained(TaskCompletionSource drained) {
		drained.TrySetResult();
		return new HttpResponseMessage(HttpStatusCode.Accepted);
	}

	internal static HttpResponseMessage Status(int build) => new(HttpStatusCode.OK) {
		Content = new StringContent(
			$$"""{"buildNumber":"0.2.1.{{build}}","spawnContract":{{RunnerIdentity.SpawnContract}}}"""),
	};

	internal static HttpResponseMessage Healthy() => new(HttpStatusCode.OK) {
		Content = new StringContent("""{"healthy":true,"activeOperations":[]}"""),
	};

	internal sealed class StubHttpHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler {
		public StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> respond)
			: this(request => Task.FromResult(respond(request))) { }

		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
			respond(request);
	}
}
