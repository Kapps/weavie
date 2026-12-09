using System.Diagnostics;
using Weavie.Core.FileSystem;
using Weavie.Core.Git;
using Weavie.Core.Worktrees;
using Xunit;

namespace Weavie.Core.Tests;

/// <summary>
/// End-to-end tests against a real temporary git repository (<see cref="GitService"/> +
/// <see cref="WorktreeManager"/> + <see cref="WorktreeRegistry"/>): create/list/remove round-trips, the
/// dirty-removal guard, externally-removed worktrees surfaced as orphans and pruned by reconcile, and
/// externally-created worktrees surfaced as untracked. Requires <c>git</c> on PATH.
/// </summary>
public sealed class WorktreeIntegrationTests : IDisposable {
	private readonly TempDirectory _root = new("weavie-git-it");
	private readonly string _repo;
	private readonly GitService _git = new();

	public WorktreeIntegrationTests() {
		_repo = _root.CreateDirectory("repo");
		TempGitRepo.Init(_repo);
		File.WriteAllText(Path.Combine(_repo, "readme.txt"), "hello\n");
		TempGitRepo.Run(_repo, "add", "-A");
		TempGitRepo.Run(_repo, "commit", "-m", "initial");
	}

	private WorktreeManager NewManager() {
		var registry = new WorktreeRegistry(new LocalFileSystem(), _root.Combine("worktrees.json"));
		return new WorktreeManager(_git, registry, _repo, _root.Combine("worktrees"), NullWorktreeProvisioner.Instance);
	}

	[Fact]
	public async Task CreateListRemove_RoundTrips() {
		var manager = NewManager();

		var record = await manager.CreateAsync("feature", "main", "acp");
		Assert.True(Directory.Exists(record.Path));

		var list = await manager.ListAsync();
		Assert.Contains(list, s => s.IsPrimary);
		var feature = list.Single(s => s.Branch == "feature");
		Assert.True(feature.IsManaged);
		Assert.True(feature.Exists);

		await manager.RemoveAsync(record.Path, deleteBranch: true, force: false);

		Assert.False(Directory.Exists(record.Path));
		Assert.Empty(manager.Registry.Items);
		Assert.False(await _git.BranchExistsAsync(_repo, "feature"));
	}

	[Fact]
	public async Task ABranchSwitchedInsideTheWorktree_IsTheOneItsRecordAttachesAndDeletes() {
		var manager = NewManager();
		var record = await manager.CreateAsync("first", "main", "acp");
		TempGitRepo.Run(record.Path, "switch", "-q", "-c", "second", "main");

		var (attached, created) = await manager.AttachAsync("second", "acp");

		Assert.False(created);
		Assert.Equal(record.Path, attached.Path);
		Assert.Equal("second", attached.Branch);
		Assert.Null(manager.Registry.FindByBranch("first"));
		await manager.RemoveAsync(record.Path, deleteBranch: true, force: false);
		Assert.False(await _git.BranchExistsAsync(_repo, "second"));
		Assert.True(await _git.BranchExistsAsync(_repo, "first"));
	}

	[Fact]
	public async Task ADetachedWorktree_ReleasesItsBranchName() {
		var manager = NewManager();
		var record = await manager.CreateAsync("first", "main", "acp");
		TempGitRepo.Run(record.Path, "switch", "-q", "--detach");

		await manager.ListAsync();

		Assert.Null(manager.Registry.FindByPath(record.Path)!.Branch);
		Assert.Null(manager.Registry.FindByBranch("first"));
	}

	[Fact]
	public async Task DirtyWorktree_RemovalGuarded() {
		var manager = NewManager();
		var record = await manager.CreateAsync("wip", "main", "acp");
		File.WriteAllText(Path.Combine(record.Path, "scratch.txt"), "uncommitted\n");

		Assert.Contains(await manager.ListAsync(), status => status.Path == record.Path && status.Exists);
		await Assert.ThrowsAsync<WorktreeDirtyException>(() => manager.RemoveAsync(record.Path, deleteBranch: false, force: false));
		Assert.True(Directory.Exists(record.Path));

		await manager.RemoveAsync(record.Path, deleteBranch: true, force: true);
		Assert.False(Directory.Exists(record.Path));
		Assert.Empty(manager.Registry.Items);
	}

	[Fact]
	public async Task GetChangeState_ClassifiesCleanUntrackedAndModified() {
		var manager = NewManager();
		var record = await manager.CreateAsync("changes", "main", "acp");

		// Fresh worktree off a commit: clean, no untracked files.
		var clean = await _git.GetChangeStateAsync(record.Path);
		Assert.Equal(WorktreeChangeState.Clean, clean.State);
		Assert.Empty(clean.TrackedFiles);
		Assert.Empty(clean.UntrackedFiles);

		// A file git doesn't know about: untracked-only, and named in the list.
		File.WriteAllText(Path.Combine(record.Path, "temp.txt"), "scratch\n");
		var untracked = await _git.GetChangeStateAsync(record.Path);
		Assert.Equal(WorktreeChangeState.UntrackedOnly, untracked.State);
		Assert.Empty(untracked.TrackedFiles);
		Assert.Equal(["temp.txt"], untracked.UntrackedFiles);

		// Editing a tracked file is a tracked change even with the untracked file present — the stronger
		// classification wins, and the untracked file is still listed.
		File.WriteAllText(Path.Combine(record.Path, "readme.txt"), "edited\n");
		var modified = await _git.GetChangeStateAsync(record.Path);
		Assert.Equal(WorktreeChangeState.Modified, modified.State);
		Assert.Equal(["readme.txt"], modified.TrackedFiles);
		Assert.Equal(["temp.txt"], modified.UntrackedFiles);
	}

	[Fact]
	public async Task GetChangeState_ListsStagedAddDeleteAndRenamePaths() {
		File.WriteAllText(Path.Combine(_repo, "delete-me.txt"), "delete\n");
		File.WriteAllText(Path.Combine(_repo, "rename-me.txt"), "rename\n");
		TempGitRepo.Run(_repo, "add", "-A");
		TempGitRepo.Run(_repo, "commit", "-m", "more files");
		var record = await NewManager().CreateAsync("staged-changes", "main", "acp");

		File.WriteAllText(Path.Combine(record.Path, "readme.txt"), "edited\n");
		File.Delete(Path.Combine(record.Path, "delete-me.txt"));
		File.Move(Path.Combine(record.Path, "rename-me.txt"), Path.Combine(record.Path, "renamed.txt"));
		File.WriteAllText(Path.Combine(record.Path, "staged-new.txt"), "new\n");
		TempGitRepo.Run(record.Path, "add", "-A");

		var status = await _git.GetChangeStateAsync(record.Path);

		Assert.Equal(WorktreeChangeState.Modified, status.State);
		Assert.Equal(["delete-me.txt", "readme.txt", "renamed.txt", "staged-new.txt"], status.TrackedFiles);
		Assert.Empty(status.UntrackedFiles);
	}

	[Fact]
	public async Task ExternallyRemovedWorktree_SurfacedAsOrphan_AndReconciled() {
		var manager = NewManager();
		var record = await manager.CreateAsync("ghost", "main", "acp");

		// Remove out of band: git forgets it, the registry still has it.
		TempGitRepo.Run(_repo, "worktree", "remove", record.Path);

		var list = await manager.ListAsync();
		var ghost = list.Single(s => s.Branch == "ghost");
		Assert.True(ghost.IsOrphan);
		Assert.False(ghost.Exists);

		var report = await manager.ReconcileAsync();
		Assert.True(report.OrphansPruned >= 1);
		Assert.Null(manager.Registry.FindByBranch("ghost"));
	}

	[Fact]
	public async Task Attach_ExistingBranch_ChecksOutThatBranch() {
		var manager = NewManager();
		// A branch that exists but isn't checked out anywhere.
		TempGitRepo.Run(_repo, "branch", "existing", "main");

		var (record, _) = await manager.AttachAsync("existing", "acp");

		Assert.Equal("existing", record.Branch);
		Assert.True(Directory.Exists(record.Path));
		// HEAD attaches to the existing branch itself so commits land on it, not a fresh branch.
		Assert.Equal("existing", await _git.GetCurrentBranchAsync(record.Path));
		Assert.NotNull(manager.Registry.FindByBranch("existing"));
	}

	// A clone of the test repo whose origin then gains `branch`, one commit past anything the clone has seen.
	private string CloneThenAddRemoteBranch(string branch, bool fetched) {
		string clone = _root.Combine("clone");
		TempGitRepo.Run(_root.Path, "clone", "--quiet", "--origin", "origin", _repo, clone);
		// The developer's own git config must not decide tracking or the remote.
		TempGitRepo.Run(clone, "config", "branch.autoSetupMerge", "true");
		TempGitRepo.Run(clone, "config", "checkout.defaultRemote", "");
		TempGitRepo.Run(_repo, "branch", branch, "main");
		if (fetched) {
			TempGitRepo.Run(clone, "fetch", "--quiet");
		}

		string tree = TempGitRepo.Run(_repo, "rev-parse", "main^{tree}").Trim();
		string tip = TempGitRepo.Run(_repo, "commit-tree", tree, "-p", "main", "-m", "teammate work").Trim();
		TempGitRepo.Run(_repo, "update-ref", "refs/heads/" + branch, tip);
		return clone;
	}

	private WorktreeManager NewManager(string repo) => new(
		_git,
		new WorktreeRegistry(new LocalFileSystem(), _root.Combine("clone-worktrees.json")),
		repo,
		_root.Combine("clone-worktrees"),
		NullWorktreeProvisioner.Instance);

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task Attach_BranchOnlyOnTheRemote_CreatesALocalBranchTrackingIt(bool fetched) {
		string clone = CloneThenAddRemoteBranch("teammate", fetched);

		var (record, created) = await NewManager(clone).AttachAsync("teammate", "acp");

		Assert.True(created);
		Assert.Equal("teammate", await _git.GetCurrentBranchAsync(record.Path));
		Assert.Equal("origin/teammate", TempGitRepo.Run(record.Path, "rev-parse", "--abbrev-ref", "@{upstream}").Trim());
		Assert.Equal(TempGitRepo.Run(_repo, "rev-parse", "teammate"), TempGitRepo.Run(record.Path, "rev-parse", "HEAD"));
	}

	[Fact]
	public async Task Attach_BranchOnSeveralRemotes_Throws() {
		string clone = CloneThenAddRemoteBranch("teammate", fetched: false);
		TempGitRepo.Run(clone, "remote", "add", "fork", _repo);

		var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => NewManager(clone).AttachAsync("teammate", "acp"));

		Assert.Contains("fork, origin", ex.Message, StringComparison.Ordinal);
	}

	[Fact]
	public async Task Attach_BranchOnSeveralRemotes_UsesGitsDefaultRemote() {
		string clone = CloneThenAddRemoteBranch("teammate", fetched: false);
		TempGitRepo.Run(clone, "remote", "add", "fork", _repo);
		TempGitRepo.Run(clone, "config", "checkout.defaultRemote", "fork");

		var (record, _) = await NewManager(clone).AttachAsync("teammate", "acp");

		Assert.Equal("fork/teammate", TempGitRepo.Run(record.Path, "rev-parse", "--abbrev-ref", "@{upstream}").Trim());
	}

	[Fact]
	public async Task Attach_BranchOnOneRemote_IgnoresADefaultRemoteWithoutIt() {
		string clone = CloneThenAddRemoteBranch("teammate", fetched: false);
		string empty = _root.CreateDirectory("empty");
		TempGitRepo.InitCommitted(empty);
		TempGitRepo.Run(clone, "remote", "add", "fork", empty);
		TempGitRepo.Run(clone, "config", "checkout.defaultRemote", "fork");

		var (record, _) = await NewManager(clone).AttachAsync("teammate", "acp");

		Assert.Equal("origin/teammate", TempGitRepo.Run(record.Path, "rev-parse", "--abbrev-ref", "@{upstream}").Trim());
	}

	[Fact]
	public async Task RemoteBranchCommit_IgnoresARefThatOnlyEndsWithTheBranchRef() {
		string tip = TempGitRepo.Run(_repo, "rev-parse", "main").Trim();
		TempGitRepo.Run(_repo, "update-ref", "refs/tags/archive/refs/heads/teammate", tip);

		Assert.Null(await _git.RemoteBranchCommitAsync(_repo, _repo, "teammate"));
		Assert.Equal(tip, await _git.RemoteBranchCommitAsync(_repo, _repo, "main"));
	}

	[Fact]
	public async Task Attach_BranchOnTheDefaultRemote_NeverAsksTheOthers() {
		string clone = CloneThenAddRemoteBranch("teammate", fetched: false);
		TempGitRepo.Run(clone, "remote", "add", "dead", _root.Combine("missing"));
		TempGitRepo.Run(clone, "config", "checkout.defaultRemote", "origin");

		var (record, _) = await NewManager(clone).AttachAsync("teammate", "acp");

		Assert.Equal("teammate", await _git.GetCurrentBranchAsync(record.Path));
	}

	[Fact]
	public async Task Attach_BranchNowhere_Throws() {
		string clone = CloneThenAddRemoteBranch("teammate", fetched: false);

		await Assert.ThrowsAsync<InvalidOperationException>(() => NewManager(clone).AttachAsync("nope", "acp"));
	}

	[Fact]
	public async Task ListBranches_NamesAFetchedRemoteBranchOnce() {
		string clone = CloneThenAddRemoteBranch("teammate", fetched: true);

		var branches = await _git.ListBranchesAsync(clone);

		Assert.Equal(["main", "teammate"], branches);
	}

	[Fact]
	public async Task Attach_BranchCheckedOutElsewhere_Throws() {
		var manager = NewManager();
		// 'main' is checked out in the primary repo, so a second worktree can't attach to it.
		await Assert.ThrowsAsync<GitException>(() => manager.AttachAsync("main", "acp"));
	}

	[Fact]
	public async Task ListBranches_ReturnsLocalBranches() {
		TempGitRepo.Run(_repo, "branch", "alpha", "main");
		TempGitRepo.Run(_repo, "branch", "beta", "main");

		var branches = await _git.ListBranchesAsync(_repo);

		Assert.Contains("main", branches);
		Assert.Contains("alpha", branches);
		Assert.Contains("beta", branches);
	}

	[Fact]
	public async Task ListRefs_IncludesRemoteTrackingBranches_MinusRemoteHead() {
		TempGitRepo.Run(_repo, "branch", "alpha", "main");
		string head = TempGitRepo.Run(_repo, "rev-parse", "main").Trim();
		// A remote-tracking branch + its symbolic HEAD, without a live remote — the state a fetch leaves behind.
		TempGitRepo.Run(_repo, "update-ref", "refs/remotes/origin/master", head);
		TempGitRepo.Run(_repo, "symbolic-ref", "refs/remotes/origin/HEAD", "refs/remotes/origin/master");
		// A real remote branch whose last segment is literally HEAD — a diff target, not a symbolic alias.
		TempGitRepo.Run(_repo, "update-ref", "refs/remotes/origin/feature/HEAD", head);

		var refs = await _git.ListRefsAsync(_repo);

		Assert.Contains("main", refs);
		Assert.Contains("alpha", refs);
		Assert.Contains("origin/master", refs);
		// A deeper "…/HEAD" is a real branch, kept; only the remote's own symbolic HEAD alias is dropped.
		Assert.Contains("origin/feature/HEAD", refs);
		Assert.DoesNotContain("origin", refs);
		Assert.DoesNotContain("origin/HEAD", refs);
		// Local branches sort ahead of remotes, so the typeahead is local-first.
		Assert.True(refs.ToList().IndexOf("main") < refs.ToList().IndexOf("origin/master"));
	}

	[Fact]
	public async Task ExternallyCreatedWorktree_SurfacedAsUntracked() {
		var manager = NewManager();
		string manualPath = _root.Combine("manual");
		TempGitRepo.Run(_repo, "worktree", "add", "-b", "manual", manualPath, "main");

		var list = await manager.ListAsync();
		var manual = list.Single(s => s.Branch == "manual");
		Assert.True(manual.IsUntracked);
		Assert.False(manual.IsManaged);
	}

	[Fact]
	public async Task HalfRemovedWorktree_DirectoryRemains_DeletedDirectly() {
		var manager = NewManager();
		var record = await manager.CreateAsync("half", "main", "acp");

		// Simulate a lock-induced half-removal: git's record is gone but the directory remains on disk with
		// leftover files (the state a Windows file lock leaves behind), and the registry row survives.
		TempGitRepo.Run(_repo, "worktree", "remove", "--force", record.Path);
		Directory.CreateDirectory(record.Path);
		File.WriteAllText(Path.Combine(record.Path, "leftover.txt"), "locked\n");

		// git can't finish this, so RemoveAsync deletes the (owned) directory directly rather than leaking it.
		await manager.RemoveAsync(record.Path, deleteBranch: false, force: false);

		Assert.False(Directory.Exists(record.Path));
		Assert.Null(manager.Registry.FindByBranch("half"));
	}

	[Fact]
	public async Task Remove_ClearsContentsThenGitFinalizes_RecordGone_BranchKept_NoPrune() {
		var manager = NewManager();
		var record = await manager.CreateAsync("keepbranch", "main", "acp");
		// Extra working-tree content (incl. a nested dir) that our clear step must remove before git finalizes.
		File.WriteAllText(Path.Combine(record.Path, "scratch.txt"), "wip\n");
		Directory.CreateDirectory(Path.Combine(record.Path, "nested"));
		File.WriteAllText(Path.Combine(record.Path, "nested", "deep.txt"), "deep\n");

		await manager.RemoveAsync(record.Path, deleteBranch: false, force: true);

		Assert.False(Directory.Exists(record.Path));
		Assert.Null(manager.Registry.FindByBranch("keepbranch"));
		// git removed its OWN admin record (no repo-wide prune): the worktree no longer appears...
		Assert.DoesNotContain(await manager.ListAsync(), s => s.Branch == "keepbranch");
		// ...and because deleteBranch was false, the branch itself survives — its committed work is intact.
		Assert.True(await _git.BranchExistsAsync(_repo, "keepbranch"));
	}

	[Fact]
	public async Task ManualDeletion_DoesNotFollowJunctions_PreservingTheirTargets() {
		if (!OperatingSystem.IsWindows()) {
			return; // junctions are a Windows construct; the no-follow guard matters (and is testable) there.
		}

		var manager = NewManager();
		var record = await manager.CreateAsync("withlink", "main", "acp");

		// A directory OUTSIDE the worktree whose contents MUST survive the worktree's deletion — this stands in
		// for the primary checkout that a worktree's node_modules is junctioned into during live testing.
		string target = _root.Combine("precious");
		Directory.CreateDirectory(target);
		File.WriteAllText(Path.Combine(target, "keep.txt"), "do not delete\n");

		// A junction inside the worktree pointing at it. Deleting the worktree clears its contents (this junction
		// included) before git finalizes — the clear step must unlink the junction in place, never recurse into it.
		string junction = Path.Combine(record.Path, "linked");
		RunCmd(record.Path, "mklink", "/J", junction, target);
		Assert.True(File.Exists(Path.Combine(junction, "keep.txt"))); // the junction resolves to the target

		await manager.RemoveAsync(record.Path, deleteBranch: false, force: true);

		Assert.False(Directory.Exists(record.Path)); // worktree (and the junction entry) gone
		Assert.True(Directory.Exists(target)); // the junction's TARGET survived — we never recursed through it
		Assert.True(File.Exists(Path.Combine(target, "keep.txt")));
	}

	// Runs a cmd.exe builtin (e.g. `mklink /J` to create a junction, which needs no elevation). Windows-only.
	private static void RunCmd(string workingDirectory, params string[] args) {
		var info = new ProcessStartInfo {
			FileName = "cmd.exe",
			WorkingDirectory = workingDirectory,
			UseShellExecute = false,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			CreateNoWindow = true,
		};
		info.ArgumentList.Add("/c");
		foreach (string arg in args) {
			info.ArgumentList.Add(arg);
		}

		using var process = Process.Start(info)!;
		_ = process.StandardOutput.ReadToEnd();
		string error = process.StandardError.ReadToEnd();
		process.WaitForExit();
		if (process.ExitCode != 0) {
			throw new InvalidOperationException($"cmd {string.Join(' ', args)} failed (exit {process.ExitCode}): {error.Trim()}");
		}
	}

	public void Dispose() => _root.Dispose();
}
