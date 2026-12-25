using Weavie.Core;
using Weavie.Core.FileSystem;
using Weavie.Core.Git;
using Weavie.Core.Sessions;
using Weavie.Core.Workspaces;

namespace Weavie.Runner;

/// <summary>
/// The folders opened on this machine, most recent first, and the worker of each one that is open. Every workspace
/// has a process of its own, so one crashing, hanging or updating leaves the others running.
/// </summary>
public sealed class RunnerWorkspaces : IAsyncDisposable {
	private readonly LocalFileSystem _files = new();
	private readonly RecentWorkspaces _known;
	private readonly WorkspaceFolders _folders;
	private readonly Func<string?, BackendManager> _createWorker;
	private readonly Lock _gate = new();
	private readonly Dictionary<string, BackendManager> _open = [];
	private readonly Dictionary<string, (string Phase, string? Detail)> _updates = [];

	/// <summary>Creates the set remembered in <paramref name="path"/>, whose workers <paramref name="createWorker"/> builds from a folder.</summary>
	public RunnerWorkspaces(string path, Func<string?, BackendManager> createWorker) {
		_known = new RecentWorkspaces(_files, path);
		_folders = new WorkspaceFolders(_files, new GitService());
		_createWorker = createWorker;
	}

	/// <summary>Raised when a workspace's worker first starts.</summary>
	public event Action<BackendManager>? Opened;

	/// <summary>The folders opened here that still exist, most recent first.</summary>
	public IReadOnlyList<string> Known => [.. _known.Items.OfType<Workspace.Local>().Select(workspace => workspace.Folder).Where(Directory.Exists)];

	/// <summary>The worker of workspace <paramref name="id"/>, started if its folder is known; null when it isn't.</summary>
	public WorkspaceBackend? Find(string? id) =>
		Known.FirstOrDefault(folder => WorkspaceBackend.IdOf(folder) == id) is { } known ? Start(known) : null;

	/// <summary>The worker of the workspace opened last, or of the home screen when there is none.</summary>
	public WorkspaceBackend OpenMostRecent() => Start(Known is [var last, ..] ? last : null);

	/// <summary>The worker of <paramref name="id"/> when it was already started.</summary>
	public WorkspaceBackend? Running(string id) {
		lock (_gate) return _open.GetValueOrDefault(id)?.Current;
	}

	/// <summary>Opens <paramref name="folder"/> and remembers it as the most recent.</summary>
	public WorkspaceBackend Open(string folder) {
		var workspace = new Workspace.Local(Path.TrimEndingDirectorySeparator(folder));
		if (!Directory.Exists(workspace.Folder)) throw new DirectoryNotFoundException($"{workspace.Folder} isn't a folder on this machine.");
		if (_known.LastOpened != workspace) _known.Add(workspace);
		return Start(workspace.Folder);
	}

	/// <summary>
	/// Opens the known checkout of <paramref name="origin"/> in <paramref name="connected"/>, or else the most recent one.
	/// Returns null when there is none.
	/// </summary>
	public async Task<WorkspaceBackend?> OpenRepoAsync(string origin, string? connected, CancellationToken ct) {
		string? id = connected is null ? null : WorkspaceBackend.IdOf(connected);
		var folders = Known.OrderByDescending(folder => WorkspaceBackend.IdOf(folder) == id);
		return await _folders.FindAsync(folders, origin, ct).ConfigureAwait(false) is { } found ? Start(found) : null;
	}

	/// <summary><paramref name="folder"/>'s <c>origin</c>, without credentials.</summary>
	public async Task<string?> OriginAsync(string folder, CancellationToken ct) =>
		await _folders.OriginAsync(folder, ct).ConfigureAwait(false) is { } origin ? RepoOrigin.WithoutCredentials(origin) : null;

	/// <summary>
	/// The folders inside <paramref name="path"/>. With none given, a repo is looked for beside the workspace opened
	/// last, and anything else starts in the home folder.
	/// </summary>
	public Task<WorkspaceFolderListing> ListFoldersAsync(string? path, string? origin, CancellationToken ct) =>
		_folders.ListAsync(
			path
				?? (origin is not null && Known is [var last, ..] ? Path.GetDirectoryName(last) : null)
				?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
			origin,
			ct);

	/// <summary>Starts the workspaces whose sessions were running when the runner last stopped.</summary>
	public void Restore() {
		foreach (string folder in Known.Where(HadLoadedSessions)) Start(folder);
	}

	/// <summary>The status of the worker serving <paramref name="backend"/>.</summary>
	public Task<string> StatusAsync(WorkspaceBackend backend) => WorkerOf(backend).StatusAsync(backend);

	/// <summary>Completes once <paramref name="backend"/>'s worker answers requests; throws when it gave up starting.</summary>
	public Task ReadyAsync(WorkspaceBackend backend, CancellationToken ct) => WorkerOf(backend).ReadyAsync(backend, ct);

	/// <summary>Brings every open workspace onto the staged build, each when its own sessions are quiet.</summary>
	public Task ApplyStagedUpdateAsync(VersionStore store, CancellationToken ct) {
		ArgumentNullException.ThrowIfNull(store);
		return Task.WhenAll(OpenWorkers().Select(worker => worker.ApplyStagedUpdateAsync(UpdateOf(worker, store), ct)));
	}

	/// <summary>Confirms the staged build on <paramref name="worker"/>, which already started from it.</summary>
	public Task ConfirmStagedWorkerAsync(BackendManager worker, VersionStore store, CancellationToken ct) {
		ArgumentNullException.ThrowIfNull(worker);
		ArgumentNullException.ThrowIfNull(store);
		return worker.ConfirmStagedWorkerAsync(UpdateOf(worker, store), ct);
	}

	/// <summary>What updating the open workspaces needs a person to know most, or null when nothing is going on.</summary>
	public (string Phase, string? Detail)? UpdateState {
		get {
			lock (_gate) {
				return _updates.Count == 0 ? null : _updates.Values.MaxBy(update => Array.IndexOf(["updating", "rolled-back", "failed"], update.Phase));
			}
		}
	}

	private BackendManager WorkerOf(WorkspaceBackend backend) {
		ArgumentNullException.ThrowIfNull(backend);
		lock (_gate) return _open[backend.Id];
	}

	private WorkspaceBackend Start(string? folder) {
		string id = folder is null ? WorkspaceBackend.HomeId : WorkspaceBackend.IdOf(folder);
		BackendManager worker;
		WorkspaceBackend backend;
		lock (_gate) {
			if (_open.TryGetValue(id, out var open)) return open.Ensure();
			worker = _createWorker(folder);
			backend = worker.Ensure();
			_open.Add(id, worker);
		}
		Opened?.Invoke(worker);
		return backend;
	}

	// A session file this build can't read is the worker's to report, so the workspace opens and shows it.
	private bool HadLoadedSessions(string folder) {
		string sessions = WeaviePaths.WorkspaceSessionsFile(WorkspaceId.ForPath(folder));
		try {
			return File.Exists(sessions) && SessionStore.ReadSnapshot(_files, sessions).Items.Any(session => session.Loaded);
		} catch (System.Text.Json.JsonException) {
			return true;
		}
	}

	private WorkerUpdate UpdateOf(BackendManager worker, VersionStore store) {
		var backend = worker.Ensure();
		return new WorkerUpdate(
			store,
			(phase, detail) => {
				lock (_gate) {
					if (phase == "idle") _updates.Remove(backend.Id);
					else _updates[backend.Id] = (phase, $"{backend.Label}: {detail}");
				}
			},
			() => Settle(store));
	}

	// A build is good once every workspace that runs has passed on it; until then the previous one stays to go back to.
	private void Settle(VersionStore store) {
		var workers = OpenWorkers();
		if (store.StagedBuild is { } staged
			&& staged != store.ConfirmedGoodBuild
			&& workers.All(worker => worker.PassedBuild == staged || worker.Current?.Status == "failed")
			&& workers.Any(worker => worker.PassedBuild == staged)) {
			store.MarkConfirmedGood(staged);
		}
		store.Prune(workers.Select(worker => worker.Current?.Executable).OfType<string>());
	}

	private BackendManager[] OpenWorkers() {
		lock (_gate) return [.. _open.Values];
	}

	/// <inheritdoc/>
	public async ValueTask DisposeAsync() {
		foreach (var worker in OpenWorkers()) await worker.DisposeAsync().ConfigureAwait(false);
	}
}
