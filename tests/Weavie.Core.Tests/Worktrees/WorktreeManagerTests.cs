using Weavie.Core.FileSystem;
using Weavie.Core.Git;
using Weavie.Core.Worktrees;
using Xunit;

namespace Weavie.Core.Tests;

/// <summary>
/// <see cref="WorktreeManager"/> orchestration and its classification of every worktree against the
/// registry: managed/primary/orphan/untracked, the dirty-removal guard, and reconcile
/// pruning. Uses a <see cref="FakeGitService"/> for deterministic logic without a real repository.
/// </summary>
public sealed class WorktreeManagerTests : IDisposable {
	private const string RegistryPath = "/weavie-wt-mgr-tests/worktrees.json";
	private readonly TempDirectory _temp = new("weavie-wt-mgr-tests");

	public WorktreeManagerTests() {
		RepoRoot = _temp.CreateDirectory("repo");
	}

	private string RepoRoot { get; }

	private string WorktreesDir => _temp.Combine("worktrees");

	public void Dispose() => _temp.Dispose();

	private (WorktreeManager Manager, WorktreeRegistry Registry, FakeGitService Git) NewManager() {
		var registry = new WorktreeRegistry(new InMemoryFileSystem(), RegistryPath);
		var git = new FakeGitService { DefaultBranch = "main" };
		git.Worktrees.Add(new GitWorktree { Path = RepoRoot, Branch = "main", Head = "primary" });
		var manager = new WorktreeManager(git, registry, RepoRoot, WorktreesDir, NullWorktreeProvisioner.Instance);
		return (manager, registry, git);
	}

	[Fact]
	public async Task Create_AddsWorktreeAndRecord() {
		var (manager, registry, git) = NewManager();

		var record = await manager.CreateAsync("feature", "main", "acp");

		Assert.Equal("feature", record.Branch);
		Assert.StartsWith(WorktreesDir, record.Path);
		Assert.Single(registry.Items);
		Assert.Contains(git.Worktrees, w => w.Branch == "feature");
		Assert.Contains("feature", git.Branches);
	}

	[Fact]
	public async Task Create_WithProvider_RecordsProvider() {
		var (manager, registry, _) = NewManager();

		var record = await manager.CreateAsync("feature", "main", "acp");

		Assert.Equal("acp", record.AgentProviderId);
		Assert.Equal("acp", Assert.Single(registry.Items).AgentProviderId);
	}

	[Fact]
	public async Task Create_SlugCollision_AllocatesSuffixedPath() {
		var (manager, _, _) = NewManager();

		// Two distinct branches that slugify to the same leaf must land in distinct directories: the second
		// gets a "-2" suffix rather than colliding on the first's path.
		var first = await manager.CreateAsync("feature/a", "main", "acp");
		var second = await manager.CreateAsync("feature-a", "main", "acp");

		Assert.Equal(Path.Combine(WorktreesDir, "feature-a"), first.Path);
		Assert.Equal(Path.Combine(WorktreesDir, "feature-a-2"), second.Path);
	}

	[Fact]
	public async Task Create_BranchSlugifyingToEmpty_FallsBackToSessionSlug() {
		var (manager, _, _) = NewManager();

		// A branch whose every character is stripped by slugification leaves no leaf; the path falls back to
		// the "session" slug rather than landing directly on the worktrees dir.
		var record = await manager.CreateAsync("///", "main", "acp");

		Assert.Equal(Path.Combine(WorktreesDir, "session"), record.Path);
	}

	[Fact]
	public async Task Create_ExistingBranch_Throws() {
		var (manager, _, git) = NewManager();
		git.Branches.Add("feature");

		await Assert.ThrowsAsync<InvalidOperationException>(() => manager.CreateAsync("feature", "main", "acp"));
	}

	[Fact]
	public async Task Attach_ExistingBranch_AddsWorktreeAndRecord() {
		var (manager, registry, git) = NewManager();
		git.Branches.Add("feature");

		var (record, _) = await manager.AttachAsync("feature", "acp");

		Assert.Equal("feature", record.Branch);
		Assert.StartsWith(WorktreesDir, record.Path);
		Assert.Single(registry.Items);
		Assert.Contains(git.Worktrees, w => w.Branch == "feature" && w.Path == record.Path);
	}

	[Fact]
	public async Task Attach_WithProvider_RecordsProvider() {
		var (manager, registry, git) = NewManager();
		git.Branches.Add("feature");

		var (record, _) = await manager.AttachAsync("feature", "acp");

		Assert.Equal("acp", record.AgentProviderId);
		Assert.Equal("acp", Assert.Single(registry.Items).AgentProviderId);
	}

	[Fact]
	public async Task Attach_MissingBranch_Throws() {
		var (manager, _, _) = NewManager();

		await Assert.ThrowsAsync<InvalidOperationException>(() => manager.AttachAsync("nope", "acp"));
	}

	[Fact]
	public async Task Attach_AlreadyTracked_ReturnsExistingRecord_WithoutDuplicating() {
		var (manager, registry, git) = NewManager();
		git.Branches.Add("feature");
		var (first, _) = await manager.AttachAsync("feature", "acp");
		int worktreeCountAfterFirst = git.Worktrees.Count;

		var (second, _) = await manager.AttachAsync("feature", "acp");

		Assert.Equal(first.Path, second.Path);
		Assert.Single(registry.Items);
		Assert.Equal(worktreeCountAfterFirst, git.Worktrees.Count); // no duplicate git worktree add
	}

	[Fact]
	public async Task Attach_AlreadyTracked_PreservesProvider() {
		var (manager, _, git) = NewManager();
		git.Branches.Add("feature");
		var (first, _) = await manager.AttachAsync("feature", "acp");

		var (second, _) = await manager.AttachAsync("feature", "claude");

		Assert.Equal(first.Path, second.Path);
		Assert.Equal("acp", second.AgentProviderId);
	}

	[Fact]
	public async Task List_ClassifiesOwnershipWithoutProbingWorkingTrees() {
		var (manager, registry, git) = NewManager();

		// Managed worktrees appear without inspecting their contents.
		string donePath = Path.Combine(WorktreesDir, "done");
		git.Worktrees.Add(new GitWorktree { Path = donePath, Branch = "done", Head = "d1" });
		registry.Add(new WorktreeRecord { Branch = "done", Path = donePath, CreatedAtUtc = DateTimeOffset.UnixEpoch, AgentProviderId = "acp" });

		// Discovery includes dirty worktrees.
		string wipPath = Path.Combine(WorktreesDir, "wip");
		git.Worktrees.Add(new GitWorktree { Path = wipPath, Branch = "wip", Head = "w1" });
		registry.Add(new WorktreeRecord { Branch = "wip", Path = wipPath, CreatedAtUtc = DateTimeOffset.UnixEpoch, AgentProviderId = "acp" });
		git.DirtyPaths.Add(wipPath);

		// Untracked: git knows it, the registry does not, and it lives outside Weavie's owned directory.
		string extPath = Path.Combine(Path.GetDirectoryName(WorktreesDir)!, "external");
		git.Worktrees.Add(new GitWorktree { Path = extPath, Branch = "external", Head = "e1" });

		// Orphan: registry has it, git no longer does.
		string gonePath = Path.Combine(WorktreesDir, "gone");
		registry.Add(new WorktreeRecord { Branch = "gone", Path = gonePath, CreatedAtUtc = DateTimeOffset.UnixEpoch, AgentProviderId = "acp" });

		var list = await manager.ListAsync();

		var primary = list.Single(s => s.IsPrimary);
		Assert.Equal(RepoRoot, primary.Path);

		var done = list.Single(s => s.Branch == "done");
		Assert.True(done.IsManaged);

		var wip = list.Single(s => s.Branch == "wip");
		Assert.True(wip.IsManaged);

		var external = list.Single(s => s.Branch == "external");
		Assert.True(external.IsUntracked);
		Assert.False(external.IsManaged);

		var gone = list.Single(s => s.Branch == "gone");
		Assert.True(gone.IsOrphan);
		Assert.False(gone.Exists);
		Assert.Empty(git.DirtyProbes);
	}

	[Fact]
	public async Task ListAndRecover_OwnedDirectorySurvivesMissingRegistryMetadata() {
		var (manager, registry, git) = NewManager();
		string path = Path.Combine(WorktreesDir, "recovered");
		git.Worktrees.Add(new GitWorktree { Path = path, Branch = "recovered", Head = "r1" });

		var status = (await manager.ListAsync()).Single(item => item.Branch == "recovered");
		manager.RecoverOwnedRecord(status, "acp");

		Assert.True(status.IsManaged);
		Assert.False(status.IsUntracked);
		var record = Assert.Single(registry.Items);
		Assert.Equal("recovered", record.Branch);
		Assert.Equal("acp", record.AgentProviderId);
	}

	[Fact]
	public async Task List_PrunableGitWorktree_DoesNotProbeMissingDirectory() {
		var (manager, _, git) = NewManager();
		string stalePath = Path.Combine(WorktreesDir, "stale");
		git.Worktrees.Add(new GitWorktree { Path = stalePath, Branch = "stale", Head = "s1", IsPrunable = true });
		git.DirtyProbeFailures.Add(stalePath);

		var list = await manager.ListAsync();

		var stale = list.Single(s => s.Branch == "stale");
		Assert.False(stale.Exists);
		Assert.Equal(0, (await manager.ReconcileAsync()).OrphansPruned);
		Assert.Equal(0, (await manager.ReconcileAsync()).OrphansPruned);
	}

	[Fact]
	public async Task List_DetachedOwnedDirectoryRemainsManagedWithoutRegistryMetadata() {
		var (manager, _, git) = NewManager();
		string path = Path.Combine(WorktreesDir, "detached");
		git.Worktrees.Add(new GitWorktree { Path = path, Branch = null, Head = "d1" });

		var status = (await manager.ListAsync()).Single(item => item.Path == path);

		Assert.True(status.IsManaged);
		Assert.False(status.IsUntracked);
		Assert.Null(status.Branch);
	}

	[Fact]
	public async Task Remove_Dirty_WithoutForce_Throws_AndKeepsWorktree() {
		var (manager, registry, git) = NewManager();
		string wipPath = Path.Combine(WorktreesDir, "wip");
		git.Worktrees.Add(new GitWorktree { Path = wipPath, Branch = "wip", Head = "w1" });
		registry.Add(new WorktreeRecord { Branch = "wip", Path = wipPath, CreatedAtUtc = DateTimeOffset.UnixEpoch, AgentProviderId = "acp" });
		git.DirtyPaths.Add(wipPath);

		await Assert.ThrowsAsync<WorktreeDirtyException>(() => manager.RemoveAsync(wipPath, deleteBranch: false, force: false));

		Assert.Contains(git.Worktrees, w => w.Branch == "wip");
		Assert.NotNull(registry.FindByBranch("wip"));
		Assert.Equal([wipPath], git.DirtyProbes);
	}

	[Fact]
	public async Task Remove_Dirty_WithForce_RemovesAndDeletesBranch() {
		var (manager, registry, git) = NewManager();
		string wipPath = Path.Combine(WorktreesDir, "wip");
		git.Worktrees.Add(new GitWorktree { Path = wipPath, Branch = "wip", Head = "w1" });
		git.Branches.Add("wip");
		registry.Add(new WorktreeRecord { Branch = "wip", Path = wipPath, CreatedAtUtc = DateTimeOffset.UnixEpoch, AgentProviderId = "acp" });
		git.DirtyPaths.Add(wipPath);

		await manager.RemoveAsync(wipPath, deleteBranch: true, force: true);

		Assert.DoesNotContain(git.Worktrees, w => w.Branch == "wip");
		Assert.DoesNotContain("wip", git.Branches);
		Assert.Null(registry.FindByBranch("wip"));
	}

	[Fact]
	public async Task Remove_TransientFileLock_RetriesThenSucceeds() {
		var (manager, registry, git) = NewManager();
		string wtPath = Path.Combine(WorktreesDir, "locked");
		git.Worktrees.Add(new GitWorktree { Path = wtPath, Branch = "locked", Head = "l1" });
		registry.Add(new WorktreeRecord { Branch = "locked", Path = wtPath, CreatedAtUtc = DateTimeOffset.UnixEpoch, AgentProviderId = "acp" });
		// The first attempt loses to a transient file lock; the bounded retry succeeds.
		git.RemoveWorktreeFailures.Enqueue(new GitException(
			"git worktree remove failed (exit 255): error: failed to delete '...': Directory not empty"));
		var logs = new List<string>();
		manager.Log += logs.Add;

		await manager.RemoveAsync(wtPath, deleteBranch: false, force: false);

		Assert.DoesNotContain(git.Worktrees, w => w.Branch == "locked");
		Assert.Null(registry.FindByBranch("locked"));
		Assert.Contains(logs, l => l.Contains("retrying", StringComparison.Ordinal));
	}

	[Fact]
	public async Task Remove_OwnedWorktree_ClearsContentsKeepingGit_ThenLetsGitFinalize() {
		var (manager, registry, git) = NewManager();
		string wtPath = _temp.CreateDirectory("worktrees", "owned-" + Guid.NewGuid().ToString("n"));
		File.WriteAllText(Path.Combine(wtPath, ".git"), "gitdir: ../repo/.git/worktrees/owned\n");
		File.WriteAllText(Path.Combine(wtPath, "leftover.txt"), "x");
		Directory.CreateDirectory(Path.Combine(wtPath, "sub"));
		File.WriteAllText(Path.Combine(wtPath, "sub", "nested.txt"), "y");
		var clearedAtRemove = new List<string>();
		git.Worktrees.Add(new GitWorktree { Path = wtPath, Branch = "owned", Head = "o1" });
		registry.Add(new WorktreeRecord { Branch = "owned", Path = wtPath, CreatedAtUtc = DateTimeOffset.UnixEpoch, AgentProviderId = "acp" });
		// Capture the on-disk state at the moment git is asked to finalize: the working tree must be cleared
		// down to just the .git link so git's removal runs against an empty tree (no lock race).
		git.OnRemoveWorktree = p => clearedAtRemove.AddRange(Directory.EnumerateFileSystemEntries(p).Select(Path.GetFileName)!);

		await manager.RemoveAsync(wtPath, deleteBranch: false, force: false);

		Assert.Equal([".git"], clearedAtRemove); // only the git link survived our clear; git then removed it
		Assert.False(Directory.Exists(wtPath)); // git (the fake) finalized the removal
		Assert.Null(registry.FindByBranch("owned"));
	}

	[Fact]
	public async Task Remove_OwnedWorktree_GitStillFailsAfterClearing_DeletesRemainingDirectory() {
		var (manager, registry, git) = NewManager();
		string wtPath = _temp.CreateDirectory("worktrees", "broken-" + Guid.NewGuid().ToString("n"));
		File.WriteAllText(Path.Combine(wtPath, ".git"), "gitdir: nowhere\n");
		File.WriteAllText(Path.Combine(wtPath, "leftover.txt"), "x");
		git.Worktrees.Add(new GitWorktree { Path = wtPath, Branch = "broken", Head = "b1" });
		registry.Add(new WorktreeRecord { Branch = "broken", Path = wtPath, CreatedAtUtc = DateTimeOffset.UnixEpoch, AgentProviderId = "acp" });
		// git can't finalize even against the cleared tree (a pre-broken .git linkage): not a transient lock,
		// so no retry — we delete the remaining directory ourselves rather than leak it.
		git.RemoveWorktreeFailures.Enqueue(new GitException("git worktree remove failed (exit 128): fatal: validation failed, cannot remove working tree: '.git' does not exist"));
		var logs = new List<string>();
		manager.Log += logs.Add;

		await manager.RemoveAsync(wtPath, deleteBranch: false, force: true);

		Assert.False(Directory.Exists(wtPath)); // remaining directory deleted directly
		Assert.Null(registry.FindByBranch("broken"));
		Assert.DoesNotContain(logs, l => l.Contains("retrying", StringComparison.Ordinal)); // not retried as a transient lock
		Assert.Contains(logs, l => l.Contains("deleting the remaining directory directly", StringComparison.Ordinal));
	}

	[Fact]
	public async Task Remove_RepositoryGone_DeletesTheOwnedDirectoryWithoutGit() {
		var (manager, registry, git) = NewManager();
		string wtPath = _temp.CreateDirectory("worktrees", "owned-" + Guid.NewGuid().ToString("n"));
		git.Worktrees.Add(new GitWorktree { Path = wtPath, Branch = "owned", Head = "o1" });
		registry.Add(new WorktreeRecord { Branch = "owned", Path = wtPath, CreatedAtUtc = DateTimeOffset.UnixEpoch, AgentProviderId = "acp" });
		git.OnRemoveWorktree = _ => Assert.Fail("git was asked about a repository that is gone");
		Directory.Delete(RepoRoot, recursive: true);

		await manager.RemoveAsync(wtPath, deleteBranch: false, force: true);

		Assert.False(Directory.Exists(wtPath));
		Assert.Null(registry.FindByBranch("owned"));
	}

	[Fact]
	public async Task Remove_GitFailure_OutsideWorktreesDir_Propagates_WithoutDeleting() {
		var (manager, registry, git) = NewManager();
		// A worktree git tracks but that lives OUTSIDE the managed worktrees dir (e.g. one a user created by
		// hand). Weavie must not clear or delete a directory it doesn't own — git's failure surfaces instead.
		string externalPath = _temp.Combine("external-" + Guid.NewGuid().ToString("n"));
		git.Worktrees.Add(new GitWorktree { Path = externalPath, Branch = "external", Head = "e1" });
		registry.Add(new WorktreeRecord { Branch = "external", Path = externalPath, CreatedAtUtc = DateTimeOffset.UnixEpoch, AgentProviderId = "acp" });
		git.RemoveWorktreeFailures.Enqueue(new GitException("git worktree remove failed (exit 128): fatal: 'external' is not a working tree"));

		await Assert.ThrowsAsync<GitException>(() => manager.RemoveAsync(externalPath, deleteBranch: false, force: true));
		Assert.NotNull(registry.FindByBranch("external")); // not dropped — the removal genuinely failed
	}

	[Fact]
	public async Task Remove_GitUntracksButDirectoryRemains_OutsideWorktreesDir_ThrowsOrphan_WithoutDeleting() {
		var (manager, registry, git) = NewManager();
		// git no longer tracks the path, yet a directory remains at it — and it lives OUTSIDE the managed
		// worktrees dir. Weavie must surface it rather than delete a directory it doesn't own.
		string externalPath = _temp.CreateDirectory("orphan-" + Guid.NewGuid().ToString("n"));
		registry.Add(new WorktreeRecord { Branch = "orphan", Path = externalPath, CreatedAtUtc = DateTimeOffset.UnixEpoch, AgentProviderId = "acp" });

		await Assert.ThrowsAsync<WorktreeOrphanException>(() => manager.RemoveAsync(externalPath, deleteBranch: false, force: true));

		Assert.True(Directory.Exists(externalPath)); // never deleted — it's outside the managed dir
		Assert.NotNull(registry.FindByBranch("orphan")); // registry row not dropped on the surfaced failure
	}

	[Fact]
	public async Task Reconcile_PrunesOrphans_AndCountsUntracked() {
		var (manager, registry, git) = NewManager();

		string extPath = Path.Combine(Path.GetDirectoryName(WorktreesDir)!, "external");
		git.Worktrees.Add(new GitWorktree { Path = extPath, Branch = "external", Head = "e1" });

		string gonePath = Path.Combine(WorktreesDir, "gone");
		registry.Add(new WorktreeRecord { Branch = "gone", Path = gonePath, CreatedAtUtc = DateTimeOffset.UnixEpoch, AgentProviderId = "acp" });

		var report = await manager.ReconcileAsync();

		Assert.Equal(1, report.OrphansPruned);
		Assert.Equal(1, report.Untracked);
		Assert.Null(registry.FindByBranch("gone"));
		Assert.DoesNotContain(report.Statuses, s => s.Branch == "gone");
		Assert.Empty(git.DirtyProbes);
	}

	[Fact]
	public async Task Remove_RunsTeardownWhileWorktreeStillExists() {
		var registry = new WorktreeRegistry(new InMemoryFileSystem(), RegistryPath);
		var git = new FakeGitService { DefaultBranch = "main" };
		git.Worktrees.Add(new GitWorktree { Path = RepoRoot, Branch = "main", Head = "primary" });
		string wtPath = Path.Combine(WorktreesDir, "feature");
		git.Worktrees.Add(new GitWorktree { Path = wtPath, Branch = "feature", Head = "f1" });
		registry.Add(new WorktreeRecord { Branch = "feature", Path = wtPath, CreatedAtUtc = DateTimeOffset.UnixEpoch, AgentProviderId = "acp" });

		bool existedAtTeardown = false;
		var provisioner = new RecordingProvisioner(p => existedAtTeardown = git.Worktrees.Any(w => w.Path == p));
		var manager = new WorktreeManager(git, registry, RepoRoot, WorktreesDir, provisioner);

		await manager.RemoveAsync(wtPath, deleteBranch: false, force: false);

		Assert.Equal(wtPath, Assert.Single(provisioner.TeardownPaths));
		Assert.True(existedAtTeardown); // teardown ran before the worktree was removed from git
		Assert.DoesNotContain(git.Worktrees, w => w.Branch == "feature");
	}

	[Fact]
	public async Task Remove_DiscoveredCheckout_DoesNotRunTeardown() {
		var registry = new WorktreeRegistry(new InMemoryFileSystem(), RegistryPath);
		var git = new FakeGitService { DefaultBranch = "main" };
		git.Worktrees.Add(new GitWorktree { Path = RepoRoot, Branch = "main", Head = "primary" });
		string external = _temp.Combine("elsewhere");
		git.Worktrees.Add(new GitWorktree { Path = external, Branch = "manual", Head = "m1" });
		var provisioner = new RecordingProvisioner(onTeardown: null);
		var manager = new WorktreeManager(git, registry, RepoRoot, WorktreesDir, provisioner);

		await manager.RemoveAsync(external, deleteBranch: false, force: false);

		// Setup never ran in a checkout Weavie didn't create, so teardown has nothing to undo there.
		Assert.Empty(provisioner.TeardownPaths);
		Assert.DoesNotContain(git.Worktrees, worktree => worktree.Path == external);
	}

	[Fact]
	public async Task Remove_Dirty_WithoutForce_DoesNotRunTeardown() {
		var registry = new WorktreeRegistry(new InMemoryFileSystem(), RegistryPath);
		var git = new FakeGitService { DefaultBranch = "main" };
		git.Worktrees.Add(new GitWorktree { Path = RepoRoot, Branch = "main", Head = "primary" });
		string wipPath = Path.Combine(WorktreesDir, "wip");
		git.Worktrees.Add(new GitWorktree { Path = wipPath, Branch = "wip", Head = "w1" });
		registry.Add(new WorktreeRecord { Branch = "wip", Path = wipPath, CreatedAtUtc = DateTimeOffset.UnixEpoch, AgentProviderId = "acp" });
		git.DirtyPaths.Add(wipPath);
		var provisioner = new RecordingProvisioner(onTeardown: null);
		var manager = new WorktreeManager(git, registry, RepoRoot, WorktreesDir, provisioner);

		await Assert.ThrowsAsync<WorktreeDirtyException>(() => manager.RemoveAsync(wipPath, deleteBranch: false, force: false));

		Assert.Empty(provisioner.TeardownPaths); // the dirty guard precedes teardown, so a refused removal runs nothing
	}

	/// <summary>An <see cref="IWorktreeProvisioner"/> that records the paths it was asked to provision.</summary>
	private sealed class RecordingProvisioner : IWorktreeProvisioner {
		private readonly Action<string>? _onTeardown;

		public RecordingProvisioner(Action<string>? onTeardown) {
			_onTeardown = onTeardown;
		}

		public List<string> SetupPaths { get; } = [];

		public List<string> TeardownPaths { get; } = [];

		public Task<WorktreeCommandResult> RunSetupAsync(string worktreePath, CancellationToken ct) {
			SetupPaths.Add(worktreePath);
			return Task.FromResult(new WorktreeCommandResult { Ran = true });
		}

		public Task<WorktreeCommandResult> RunTeardownAsync(string worktreePath, CancellationToken ct) {
			TeardownPaths.Add(worktreePath);
			_onTeardown?.Invoke(worktreePath);
			return Task.FromResult(new WorktreeCommandResult { Ran = true });
		}
	}

	[Fact]
	public async Task List_RegistryRowCasedUnlikeGitsWorktree_IsReportedGone() {
		if (OperatingSystem.IsWindows()) return;
		var (manager, registry, git) = NewManager();
		// git tracks ".../Feature" while the registry row points at ".../feature" — a different directory off
		// Windows. Treating them as one checkout hid the row's worktree as still present, so it never pruned.
		git.Worktrees.Add(new GitWorktree {
			Path = Path.Combine(WorktreesDir, "Feature"),
			Branch = "Feature",
			Head = "a",
		});
		registry.Add(new WorktreeRecord {
			Branch = "feature",
			Path = Path.Combine(WorktreesDir, "feature"),
			CreatedAtUtc = DateTimeOffset.UnixEpoch,
			AgentProviderId = "acp",
		});

		var statuses = await manager.ListAsync();

		Assert.False(statuses.Single(s => s.Branch == "feature").Exists);
		Assert.True(statuses.Single(s => s.Branch == "Feature").Exists);
	}

	[Fact]
	public async Task List_WorktreeCasedLikeTheRepoRoot_IsNotThePrimaryCheckout() {
		if (OperatingSystem.IsWindows()) return;
		var (manager, _, git) = NewManager();
		// A distinct checkout whose path differs from the repo root only in case was reported as the primary
		// one, which hides it from the session rail.
		string shouty = _temp.Combine("REPO");
		git.Worktrees.Add(new GitWorktree { Path = shouty, Branch = "feature", Head = "b" });

		var statuses = await manager.ListAsync();

		Assert.False(statuses.Single(s => s.Path == shouty).IsPrimary);
		Assert.Equal(1, statuses.Count(s => s.IsPrimary));
	}

	[Fact]
	public async Task Remove_DirectoryUnderACaseDifferingWorktreesDir_IsNotOurs_AndSurvives() {
		if (OperatingSystem.IsWindows()) return;
		var (manager, registry, _) = NewManager();
		// The managed dir is ".../worktrees"; this path sits under ".../WORKTREES", a different directory off
		// Windows. Judging it "ours" would hand-delete a tree Weavie never provisioned.
		string foreignPath = _temp.CreateDirectory("WORKTREES", "case");
		registry.Add(new WorktreeRecord {
			Branch = "foreign",
			Path = foreignPath,
			CreatedAtUtc = DateTimeOffset.UnixEpoch,
			AgentProviderId = "acp",
		});

		await Assert.ThrowsAsync<WorktreeOrphanException>(
			() => manager.RemoveAsync(foreignPath, deleteBranch: false, force: true));

		Assert.True(Directory.Exists(foreignPath));
	}

	/// <summary>An in-memory <see cref="IGitService"/> with controllable branches, worktrees, and dirty paths.</summary>
	private sealed class FakeGitService : IGitService {
		public HashSet<string> Branches { get; } = new(StringComparer.Ordinal);

		public List<GitWorktree> Worktrees { get; } = [];

		public HashSet<string> DirtyPaths { get; } = new(StringComparer.Ordinal);

		public HashSet<string> DirtyProbeFailures { get; } = new(StringComparer.Ordinal);

		public List<string> DirtyProbes { get; } = [];

		public string? DefaultBranch { get; set; }

		public Task<bool> IsRepositoryAsync(string directory, CancellationToken ct = default) => Task.FromResult(true);

		public Task<string?> FindToplevelAsync(string directory, CancellationToken ct = default) =>
			Task.FromResult<string?>(directory);

		public Task<string> GetHeadCommitAsync(string directory, CancellationToken ct = default) => Task.FromResult("0000000");

		public Task<string?> GetCurrentBranchAsync(string directory, CancellationToken ct = default) => Task.FromResult(DefaultBranch);

		public Task FetchCommitAsync(string repositoryDirectory, string remote, string sha, CancellationToken ct = default) => Task.CompletedTask;

		public Task<string?> RemoteBranchCommitAsync(string repositoryDirectory, string remote, string branch, CancellationToken ct = default) =>
			Task.FromResult<string?>(null);

		public Task FetchBranchAsync(string repositoryDirectory, string remote, string branch, CancellationToken ct = default) => Task.CompletedTask;

		public Task<IReadOnlyList<string>> ListRemotesAsync(string directory, CancellationToken ct = default) =>
			Task.FromResult<IReadOnlyList<string>>([]);

		public Task<string> GetCheckoutDefaultRemoteAsync(string directory, CancellationToken ct = default) => Task.FromResult(string.Empty);

		public Task CreateBranchAsync(string repositoryDirectory, string branch, string sha, CancellationToken ct = default) => Task.CompletedTask;

		public Task<string?> GetRemoteUrlAsync(string repositoryDirectory, string remote, CancellationToken ct = default) => Task.FromResult<string?>(null);

		public Task<string?> MergeBaseAsync(string repositoryDirectory, string a, string b, CancellationToken ct = default) => Task.FromResult<string?>(null);

		public Task<IReadOnlyList<DiffFileChange>> DiffRefsAsync(string repositoryDirectory, string fromRef, string toRef, CancellationToken ct = default) =>
			Task.FromResult<IReadOnlyList<DiffFileChange>>([]);

		public Task<string?> ResolveCommitAsync(string repositoryDirectory, string reference, CancellationToken ct = default) => Task.FromResult<string?>(null);

		public Task<IReadOnlySet<string>> FindIgnoredAsync(string directory, IReadOnlyList<string> paths, CancellationToken ct = default) =>
			throw new NotSupportedException();

		public Task<IReadOnlyList<DiffFileChange>> DiffWorktreeAsync(string repositoryDirectory, string baseRef, CancellationToken ct = default) =>
			Task.FromResult<IReadOnlyList<DiffFileChange>>([]);

		public Task<IReadOnlyList<GitFileSnapshot>> ReadFilesAtRefsAsync(
			string repositoryDirectory,
			IReadOnlyList<(string Reference, string Path)> files,
			CancellationToken ct = default) =>
			Task.FromResult<IReadOnlyList<GitFileSnapshot>>([.. files.Select(_ => new GitFileSnapshot(false, string.Empty))]);

		public Task<GitBlame> BlameFileAsync(string worktreeDirectory, string path, CancellationToken ct = default) =>
			Task.FromResult(GitBlame.Empty);

		public Task<IReadOnlyList<GitCommit>> LogFileAsync(string worktreeDirectory, string path, int limit, CancellationToken ct = default) =>
			Task.FromResult<IReadOnlyList<GitCommit>>([]);

		public Task<IReadOnlyList<GitCommit>> LogRangeAsync(string worktreeDirectory, string from, string to, CancellationToken ct = default) =>
			Task.FromResult<IReadOnlyList<GitCommit>>([]);

		public Task<IReadOnlyList<GitLineCommit>> LogLinesAsync(string worktreeDirectory, string startCommit, string path, int startLine, int endLine, int limit, CancellationToken ct = default) =>
			Task.FromResult<IReadOnlyList<GitLineCommit>>([]);

		public Task<GitDiffHunk?> CommitHunkAsync(string worktreeDirectory, string commit, string path, int line, CancellationToken ct = default) =>
			Task.FromResult<GitDiffHunk?>(null);

		public Task<bool> BranchExistsAsync(string directory, string branch, CancellationToken ct = default) => Task.FromResult(Branches.Contains(branch));

		public Task<IReadOnlyList<string>> ListBranchesAsync(string directory, CancellationToken ct = default) =>
			Task.FromResult<IReadOnlyList<string>>([.. Branches]);

		public Task<RecentBranches> ListRecentBranchesAsync(string directory, int limit, CancellationToken ct = default) =>
			Task.FromResult(new RecentBranches("fake@weavie.dev", [.. Branches.Take(limit)], []));

		public Task<IReadOnlyList<string>> ListRefsAsync(string directory, CancellationToken ct = default) =>
			Task.FromResult<IReadOnlyList<string>>([.. Branches]);

		public Task<string?> ResolveDefaultBranchAsync(string directory, CancellationToken ct = default) =>
			throw new InvalidOperationException("Worktree discovery must not resolve the default branch.");

		public Task<IReadOnlyList<GitWorktree>> ListWorktreesAsync(string directory, CancellationToken ct = default) =>
			Task.FromResult<IReadOnlyList<GitWorktree>>([.. Worktrees]);

		public Task AddWorktreeAsync(string repositoryDirectory, string worktreePath, string newBranch, string baseRef, CancellationToken ct = default) {
			Branches.Add(newBranch);
			Worktrees.Add(new GitWorktree { Path = worktreePath, Branch = newBranch, Head = "1111111" });
			return Task.CompletedTask;
		}

		public Task AttachWorktreeAsync(string repositoryDirectory, string worktreePath, string branch, CancellationToken ct = default) {
			Worktrees.Add(new GitWorktree { Path = worktreePath, Branch = branch, Head = "2222222" });
			return Task.CompletedTask;
		}

		public Queue<Exception> RemoveWorktreeFailures { get; } = new();

		/// <summary>Observes the on-disk state at the moment `git worktree remove` is invoked (before it acts).</summary>
		public Action<string>? OnRemoveWorktree { get; set; }

		public Task RemoveWorktreeAsync(string repositoryDirectory, string worktreePath, bool force, CancellationToken ct = default) {
			if (RemoveWorktreeFailures.Count > 0) {
				return Task.FromException(RemoveWorktreeFailures.Dequeue());
			}

			OnRemoveWorktree?.Invoke(worktreePath);

			// Mirror real git: a successful `git worktree remove` drops its own admin record AND deletes the
			// working-tree directory. (The directory may not exist in pure-logic tests; deletion is best-effort.)
			Worktrees.RemoveAll(w => PathEquals(w.Path, worktreePath));
			if (Directory.Exists(worktreePath)) {
				Directory.Delete(worktreePath, recursive: true);
			}

			return Task.CompletedTask;
		}

		public Task<bool> HasUncommittedChangesAsync(string worktreeDirectory, CancellationToken ct = default) {
			DirtyProbes.Add(worktreeDirectory);
			if (DirtyProbeFailures.Any(p => PathEquals(p, worktreeDirectory))) {
				return Task.FromException<bool>(new GitException("dirty probe should not run"));
			}

			return Task.FromResult(DirtyPaths.Any(p => PathEquals(p, worktreeDirectory)));
		}

		public Task<GitStatusSummary> GetStatusSummaryAsync(string worktreeDirectory, CancellationToken ct = default) =>
			Task.FromResult(new GitStatusSummary(null, DirtyPaths.Any(p => PathEquals(p, worktreeDirectory))));

		public Task<GitDiffLineCounts> GetHeadDiffLineCountsAsync(string worktreeDirectory, CancellationToken ct = default) =>
			Task.FromResult(new GitDiffLineCounts(0, 0));

		public Task<WorktreeChangeStatus> GetChangeStateAsync(string worktreeDirectory, CancellationToken ct = default) =>
			Task.FromResult(new WorktreeChangeStatus(
				DirtyPaths.Any(p => PathEquals(p, worktreeDirectory))
					? WorktreeChangeState.Modified
					: WorktreeChangeState.Clean,
				[],
				[]));

		public Task DeleteBranchAsync(string repositoryDirectory, string branch, bool force, CancellationToken ct = default) {
			Branches.Remove(branch);
			return Task.CompletedTask;
		}

		private static bool PathEquals(string a, string b) => PathIdentity.Equals(a, b);
	}
}
