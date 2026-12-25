using System.Net;
using Weavie.Core;
using Weavie.Core.Editor;
using Weavie.Core.FileSystem;
using Weavie.Core.Processes;
using Weavie.Core.Sessions;
using Weavie.Core.Workspaces;
using Xunit;

namespace Weavie.Runner.Tests;

public sealed class RunnerWorkspacesTests : IDisposable {
	private readonly TempDirectory _root = new("weavie-runner-workspaces");

	public void Dispose() => _root.Dispose();

	[Fact]
	public async Task EachFolderHasOneWorkerOfItsOwn() {
		string weavie = _root.CreateDirectory("weavie");
		string game = _root.CreateDirectory("game");
		await using var workspaces = Workspaces(folder => UpdateFixture.Manager(folder, new HttpClient()));

		var first = workspaces.Open(weavie);
		var second = workspaces.Open(game);

		Assert.NotSame(first, second);
		Assert.NotEqual(first.Port, second.Port);
		Assert.Same(first, workspaces.Open(weavie + Path.DirectorySeparatorChar));
		Assert.Same(second, workspaces.Find(second.Id));
		Assert.Equal([weavie, game], workspaces.Known);
	}

	[Fact]
	public async Task OnlyOpenedFoldersAreServed() {
		string folder = _root.CreateDirectory("never-opened");
		await using var workspaces = Workspaces(path => UpdateFixture.Manager(path, new HttpClient()));

		Assert.Null(workspaces.Find(WorkspaceBackend.IdOf(folder)));
		Assert.Throws<DirectoryNotFoundException>(() => workspaces.Open(_root.Combine("missing")));
		Assert.Equal(WorkspaceBackend.HomeId, workspaces.OpenMostRecent().Id);
		workspaces.Open(folder);
		Assert.Equal(folder, workspaces.OpenMostRecent().WorkspaceRoot);
	}

	[Fact]
	public async Task ARestartStartsTheWorkspacesThatHadRunningSessions() {
		string busy = _root.CreateDirectory("busy");
		string idle = _root.CreateDirectory("idle");
		await using (var before = Workspaces(folder => UpdateFixture.Manager(folder, new HttpClient()))) {
			before.Open(busy);
			before.Open(idle);
		}
		SaveSession(busy, loaded: true);
		SaveSession(idle, loaded: false);
		var opened = new List<string?>();

		await using var after = Workspaces(folder => {
			opened.Add(folder);
			return UpdateFixture.Manager(folder, new HttpClient());
		});
		after.Restore();

		Assert.Equal([busy], opened);
		Assert.Equal([idle, busy], after.Known);
	}

	[Fact]
	public async Task ABuildIsConfirmedOnceEveryWorkspacePassedOnIt() {
		var fleet = new Fleet(_root, "weavie", "game");
		await using var workspaces = fleet.Workspaces;
		UpdateFixture.StageBuild(fleet.Store, _root, 101);

		var update = workspaces.ApplyStagedUpdateAsync(fleet.Store, CancellationToken.None);
		await fleet.QuietAsync("weavie");
		await Wait.UntilAsync(() => fleet.Passed("weavie") == 101);

		Assert.Equal(100, fleet.Store.ConfirmedGoodBuild);
		Assert.Equal([100], fleet.Spawned("game"));
		Assert.Equal(("updating", "game: waiting for the workspace to go quiet"), workspaces.UpdateState);

		await fleet.QuietAsync("game");
		await update;
		Assert.Equal(101, fleet.Store.ConfirmedGoodBuild);
		Assert.Null(workspaces.UpdateState);
	}

	[Fact]
	public async Task AWorkspaceTheNewBuildBreaksGoesBackToTheOldOne() {
		var fleet = new Fleet(_root, "weavie", "game");
		await using var workspaces = fleet.Workspaces;
		UpdateFixture.StageBuild(fleet.Store, _root, 101);
		fleet.Break("game", build: 101);

		var update = workspaces.ApplyStagedUpdateAsync(fleet.Store, CancellationToken.None);
		await fleet.QuietAsync("weavie");
		await Wait.UntilAsync(() => fleet.Passed("weavie") == 101);
		await fleet.QuietAsync("game");
		await update;

		Assert.Equal([100, 101, 100], fleet.Spawned("game"));
		Assert.Equal(100, fleet.Store.StagedBuild);
		Assert.Equal("rolled-back", workspaces.UpdateState?.Phase);
		Assert.True(fleet.Store.IsKnownDigest("sha256:101"));
	}

	[Fact]
	public async Task EveryWorkspaceStartedOnABrokenBuildGoesBackToTheOldOne() {
		var fleet = new Fleet(_root);
		await using var workspaces = fleet.Workspaces;
		UpdateFixture.StageBuild(fleet.Store, _root, 101);
		string[] names = ["weavie", "game"];
		foreach (string name in names) {
			fleet.Open(name);
			fleet.Break(name, build: 101);
			fleet.Crash(name);
		}

		await Task.WhenAll(names.Select(fleet.ConfirmAsync));

		Assert.All(names, name => Assert.Equal([101, 100], fleet.Spawned(name)));
		Assert.All(names, name => Assert.Equal(100, fleet.Passed(name)));
		Assert.Equal("rolled-back", workspaces.UpdateState?.Phase);
	}

	[Fact]
	public async Task AWorkspaceThatCantStartSaysSoInsteadOfKeepingItsWindowWaiting() {
		var fleet = new Fleet(_root, "weavie", "game");
		await using var workspaces = fleet.Workspaces;
		fleet.Break("game", build: 100);

		await workspaces.ReadyAsync(fleet.Open("weavie"), CancellationToken.None);
		var refused = await Assert.ThrowsAsync<IOException>(() => workspaces.ReadyAsync(fleet.Open("game"), CancellationToken.None));

		Assert.Equal("Weavie couldn't start for game. The runner's log says why.", refused.Message);
	}

	private RunnerWorkspaces Workspaces(Func<string?, BackendManager> createWorker) =>
		new(_root.Combine("runner-workspaces.json"), createWorker);

	private static void SaveSession(string folder, bool loaded) =>
		new SessionStore(new LocalFileSystem(), WeaviePaths.WorkspaceSessionsFile(WorkspaceId.ForPath(folder))).Save([
			new SessionDescriptor {
				Id = SessionId.New(),
				Label = "main",
				LastActiveAt = null,
				Unseen = false,
				WorktreePath = folder,
				Loaded = loaded,
				AgentProviderId = "claude",
				EditorSession = EditorSession.Empty,
				ShellTerminals = [],
			},
		]);

	// Several open workspaces whose workers are supervised fakes, all running confirmed build 100.
	private sealed class Fleet {
		private readonly Dictionary<string, Worker> _workers = [];
		private readonly TempDirectory _root;

		public Fleet(TempDirectory root, params string[] names) {
			_root = root;
			Store = UpdateFixture.StoreRunning(root, 100);
			Workspaces = new RunnerWorkspaces(root.Combine("runner-workspaces.json"), folder => {
				var worker = new Worker(folder!, Store);
				_workers.Add(Path.GetFileName(folder!), worker);
				return worker.Manager;
			});
			foreach (string name in names) Open(name);
		}

		public VersionStore Store { get; }

		public RunnerWorkspaces Workspaces { get; }

		public WorkspaceBackend Open(string name) => Workspaces.Open(_root.CreateDirectory(name));

		public Task ConfirmAsync(string name) => Workspaces.ConfirmStagedWorkerAsync(_workers[name].Manager, Store, CancellationToken.None);

		public void Crash(string name) => _workers[name].Launches[^1].NotifyExited(1);

		public int? Passed(string name) => _workers[name].Manager.PassedBuild;

		public IReadOnlyList<int> Spawned(string name) => _workers[name].Spawned;

		public void Break(string name, int build) => _workers[name].Broken = build;

		// The workspace's sessions go idle, so its worker accepts the drain and exits.
		public async Task QuietAsync(string name) {
			await _workers[name].Drained.Task;
			_workers[name].Launches[^1].NotifyExited(0);
		}
	}

	private sealed class Worker {
		public Worker(string folder, VersionStore store) {
			Manager = UpdateFixture.Manager(folder, new HttpClient(new UpdateFixture.StubHttpHandler(request => request.RequestUri!.AbsolutePath switch {
				"/control/drain" => UpdateFixture.Drained(Drained),
				"/control/status" when Spawned[^1] != Broken => UpdateFixture.Status(Spawned[^1]),
				"/control/status" => new HttpResponseMessage(HttpStatusCode.NotFound),
				_ => UpdateFixture.Healthy(),
			})));
			Launches = UpdateFixture.AttachWorker(Manager, store, Spawned);
		}

		public BackendManager Manager { get; }

		public TaskCompletionSource Drained { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

		public List<int> Spawned { get; } = [];

		public List<SupervisedLaunch> Launches { get; }

		public int? Broken { get; set; }
	}
}
