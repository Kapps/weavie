using Weavie.Core.FileSystem;
using Weavie.Core.Git;

namespace Weavie.Core.Worktrees;

/// <summary>
/// Creates, lists, classifies, and removes the git worktrees backing Weavie's per-session work. Ownership is
/// enforced by the managed directory; the registry supplies metadata and is repaired when lost.
/// </summary>
public sealed class WorktreeManager {
	private readonly IGitService _git;
	private readonly IWorktreeProvisioner _provisioner;
	private readonly string _repositoryRoot;
	private readonly string _worktreesDir;

	/// <summary>
	/// Creates a manager for the repo at <paramref name="repositoryRoot"/>, placing new worktrees under
	/// <paramref name="worktreesDir"/>, tracking them in <paramref name="registry"/>, and running
	/// <paramref name="provisioner"/>'s lifecycle commands around create/remove.
	/// </summary>
	public WorktreeManager(
		IGitService git, WorktreeRegistry registry, string repositoryRoot, string worktreesDir, IWorktreeProvisioner provisioner) {
		ArgumentNullException.ThrowIfNull(git);
		ArgumentNullException.ThrowIfNull(registry);
		ArgumentException.ThrowIfNullOrEmpty(repositoryRoot);
		ArgumentException.ThrowIfNullOrEmpty(worktreesDir);
		ArgumentNullException.ThrowIfNull(provisioner);
		_git = git;
		Registry = registry;
		_repositoryRoot = repositoryRoot;
		_worktreesDir = worktreesDir;
		_provisioner = provisioner;
	}

	/// <summary>The registry of Weavie-created worktrees (subscribe to its <see cref="WorktreeRegistry.Changed"/>).</summary>
	public WorktreeRegistry Registry { get; }

	/// <summary>Diagnostic log line (e.g. a retry while a transient file lock clears during removal). Optional.</summary>
	public event Action<string>? Log;

	/// <summary>
	/// Creates a provider-bound worktree on a new branch <paramref name="branch"/> started from
	/// <paramref name="baseRef"/>, records it, and returns the record.
	/// </summary>
	public async Task<WorktreeRecord> CreateAsync(string branch, string baseRef, string agentProviderId, CancellationToken ct = default) {
		ArgumentException.ThrowIfNullOrEmpty(branch);
		ArgumentException.ThrowIfNullOrEmpty(baseRef);
		ArgumentException.ThrowIfNullOrEmpty(agentProviderId);
		if (await _git.BranchExistsAsync(_repositoryRoot, branch, ct).ConfigureAwait(false)) {
			throw new InvalidOperationException($"Branch '{branch}' already exists; pick a new branch name or open the existing session.");
		}

		string path = AllocatePath(branch);
		await _git.AddWorktreeAsync(_repositoryRoot, path, branch, baseRef, ct).ConfigureAwait(false);
		var record = new WorktreeRecord {
			Branch = branch,
			Path = PathIdentity.Normalize(path),
			CreatedAtUtc = DateTimeOffset.UtcNow,
			AgentProviderId = agentProviderId,
		};
		Registry.Add(record);
		return record;
	}

	/// <summary>
	/// Creates a provider-bound worktree on the existing branch <paramref name="branch"/>, records it, and returns
	/// the record and whether it was created now. A recorded worktree git has on that branch is returned as it is,
	/// and a branch only a remote has is fetched into a new local branch that git starts from it.
	/// </summary>
	public async Task<(WorktreeRecord Record, bool Created)> AttachAsync(string branch, string agentProviderId, CancellationToken ct = default) {
		ArgumentException.ThrowIfNullOrEmpty(branch);
		ArgumentException.ThrowIfNullOrEmpty(agentProviderId);
		SyncBranches(await _git.ListWorktreesAsync(_repositoryRoot, ct).ConfigureAwait(false));
		if (Registry.FindByBranch(branch) is { } existing) {
			return (existing, false);
		}

		string path = AllocatePath(branch);
		if (await _git.BranchExistsAsync(_repositoryRoot, branch, ct).ConfigureAwait(false)) {
			await _git.AttachWorktreeAsync(_repositoryRoot, path, branch, ct).ConfigureAwait(false);
		} else {
			string remote = await RemoteHoldingAsync(branch, ct).ConfigureAwait(false);
			await _git.FetchBranchAsync(_repositoryRoot, remote, branch, ct).ConfigureAwait(false);
			await _git.AddWorktreeAsync(_repositoryRoot, path, branch, $"refs/remotes/{remote}/{branch}", ct).ConfigureAwait(false);
		}

		var record = new WorktreeRecord {
			Branch = branch,
			Path = PathIdentity.Normalize(path),
			CreatedAtUtc = DateTimeOffset.UtcNow,
			AgentProviderId = agentProviderId,
		};
		Registry.Add(record);
		return (record, true);
	}

	// Git's own rule for a branch named without its remote: checkout.defaultRemote when it holds it, else the one remote that does.
	private async Task<string> RemoteHoldingAsync(string branch, CancellationToken ct) {
		async Task<bool> HoldsAsync(string remote) =>
			await _git.RemoteBranchCommitAsync(_repositoryRoot, remote, branch, ct).ConfigureAwait(false) is not null;

		var remotes = await _git.ListRemotesAsync(_repositoryRoot, ct).ConfigureAwait(false);
		string preferred = await _git.GetCheckoutDefaultRemoteAsync(_repositoryRoot, ct).ConfigureAwait(false);
		if (remotes.Contains(preferred, StringComparer.Ordinal) && await HoldsAsync(preferred).ConfigureAwait(false)) {
			return preferred;
		}

		List<string> holders = [];
		foreach (string remote in remotes.Where(r => r != preferred)) {
			if (await HoldsAsync(remote).ConfigureAwait(false)) {
				holders.Add(remote);
			}
		}

		return holders switch {
			[string only] => only,
			[] => throw new InvalidOperationException($"Branch '{branch}' doesn't exist here or on a remote; pick an existing branch or create a new one."),
			_ => throw new InvalidOperationException(
				$"Branch '{branch}' is on several remotes ({string.Join(", ", holders)}); set git's checkout.defaultRemote to the one to use."),
		};
	}

	// Git owns which branch a worktree has checked out; a record follows it whenever git is asked.
	private void SyncBranches(IReadOnlyList<GitWorktree> gitWorktrees) =>
		Registry.SyncBranches([.. gitWorktrees.Where(w => !w.IsBare).Select(w => (PathIdentity.Normalize(w.Path), w.Branch))]);

	/// <summary>
	/// Returns every worktree, treating the dedicated worktree directory as authoritative for ownership and the
	/// registry as metadata. Registry entries git no longer knows about are returned for pruning.
	/// </summary>
	public async Task<IReadOnlyList<WorktreeStatus>> ListAsync(CancellationToken ct = default) {
		var gitWorktrees = await _git.ListWorktreesAsync(_repositoryRoot, ct).ConfigureAwait(false);
		SyncBranches(gitWorktrees);
		string normalizedRoot = PathIdentity.Normalize(_repositoryRoot);

		var result = new List<WorktreeStatus>();
		var seen = new HashSet<string>(PathIdentity.Comparer);
		foreach (var worktree in gitWorktrees) {
			if (worktree.IsBare) {
				continue;
			}

			string normalized = PathIdentity.Normalize(worktree.Path);
			seen.Add(normalized);
			var record = Registry.FindByPath(normalized);
			bool isPrimary = PathIdentity.Comparer.Equals(normalized, normalizedRoot);
			bool isManaged = !isPrimary && Owns(normalized);
			bool exists = !worktree.IsPrunable;

			result.Add(new WorktreeStatus {
				Path = worktree.Path,
				Branch = worktree.Branch,
				AgentProviderId = record?.AgentProviderId,
				IsManaged = isManaged,
				IsPrimary = isPrimary,
				Exists = exists,
				CreatedAtUtc = record?.CreatedAtUtc,
			});
		}

		foreach (var record in Registry.Items) {
			if (seen.Contains(PathIdentity.Normalize(record.Path))) {
				continue;
			}

			result.Add(new WorktreeStatus {
				Path = record.Path,
				Branch = record.Branch,
				AgentProviderId = record.AgentProviderId,
				IsManaged = true,
				IsPrimary = false,
				Exists = false,
				CreatedAtUtc = record.CreatedAtUtc,
			});
		}

		return result;
	}

	/// <summary>Repairs metadata for an existing checkout whose owned directory proves Weavie created it.</summary>
	public void RecoverOwnedRecord(WorktreeStatus status, string agentProviderId) {
		ArgumentNullException.ThrowIfNull(status);
		ArgumentException.ThrowIfNullOrEmpty(agentProviderId);
		string normalized = PathIdentity.Normalize(status.Path);
		if (Registry.FindByPath(normalized) is not null) {
			return;
		}
		if (!status.Exists
			|| status.IsPrimary
			|| !IsWithinWorktreesDir(normalized)
			|| string.IsNullOrWhiteSpace(status.Branch)) {
			throw new InvalidOperationException($"Cannot recover ownership metadata for '{status.Path}'.");
		}

		Registry.Add(new WorktreeRecord {
			Branch = status.Branch,
			Path = normalized,
			CreatedAtUtc = status.CreatedAtUtc ?? DateTimeOffset.UtcNow,
			AgentProviderId = agentProviderId,
		});
	}

	/// <summary>
	/// Removes the worktree at <paramref name="path"/> and drops it from the registry. Refuses with
	/// <see cref="WorktreeDirtyException"/> on uncommitted changes unless <paramref name="force"/> is set.
	/// <paramref name="deleteBranch"/> also deletes the branch (force-deleted when <paramref name="force"/>).
	/// </summary>
	public async Task RemoveAsync(string path, bool deleteBranch, bool force, CancellationToken ct = default) {
		ArgumentException.ThrowIfNullOrEmpty(path);
		string normalized = PathIdentity.Normalize(path);
		// A repository whose folder is gone tracks nothing: its worktree directory is a leftover git can't finalize.
		var gitWorktrees = Directory.Exists(_repositoryRoot)
			? await _git.ListWorktreesAsync(_repositoryRoot, ct).ConfigureAwait(false)
			: [];
		SyncBranches(gitWorktrees);
		var record = Registry.FindByPath(normalized);
		bool existsInGit = gitWorktrees.Any(w => PathIdentity.Comparer.Equals(PathIdentity.Normalize(w.Path), normalized));
		if (existsInGit) {
			if (!force && await _git.HasUncommittedChangesAsync(path, ct).ConfigureAwait(false)) {
				throw new WorktreeDirtyException(path);
			}

			// Teardown while the tree still exists; best-effort (a non-zero exit is surfaced, not aborting), past the
			// dirty guard. Only where setup ran: a discovered checkout Weavie never provisioned gets no teardown.
			if (Owns(normalized)) {
				await _provisioner.RunTeardownAsync(path, ct).ConfigureAwait(false);
			}

			if (IsWithinWorktreesDir(normalized)) {
				await RemoveOwnedWorktreeAsync(path, normalized, ct).ConfigureAwait(false);
			} else {
				// Outside our managed dir: let git own removal entirely, never hand-deleting files we don't own.
				await RemoveWorktreeWithRetryAsync(path, force, ct).ConfigureAwait(false);
			}
		} else if (Directory.Exists(normalized)) {
			// git dropped its record (a non-atomic `git worktree remove` that failed to unlink) but the directory
			// remains. Nothing left for git to finalize, so delete the directory directly when we own it; an
			// arbitrary path outside the managed worktrees dir is surfaced, not deleted.
			if (!IsWithinWorktreesDir(normalized)) {
				throw new WorktreeOrphanException(normalized);
			}

			Log?.Invoke($"git no longer tracks '{normalized}' but its directory remains; deleting the directory directly");
			await DeleteDirectoryWithRetryAsync(normalized, ct).ConfigureAwait(false);
		}
		// else: untracked and already gone — nothing to remove; fall through to drop the stale registry row.

		if (deleteBranch && record?.Branch is { } branch) {
			await _git.DeleteBranchAsync(_repositoryRoot, branch, force, ct).ConfigureAwait(false);
		}

		Registry.Remove(normalized);
	}

	// A brief Windows file lock (antivirus, indexer, Explorer) can fail `git worktree remove` with "Directory not
	// empty" after our handles are released; bounded retry lets the lock clear, then the final exception propagates.
	private const int MaxRemoveAttempts = 4;
	private static readonly int[] RemoveRetryDelaysMs = [150, 350, 800];
	private static readonly string[] FileLockPhrases =
		["Directory not empty", "being used by another process", "Permission denied", "Access is denied", "Device or resource busy"];

	private async Task RemoveWorktreeWithRetryAsync(string path, bool force, CancellationToken ct) {
		for (int attempt = 1; ; attempt++) {
			try {
				await _git.RemoveWorktreeAsync(_repositoryRoot, path, force, ct).ConfigureAwait(false);
				return;
			} catch (GitException ex) when (attempt < MaxRemoveAttempts && IsTransientFileLock(ex)) {
				int delayMs = RemoveRetryDelaysMs[attempt - 1];
				Log?.Invoke($"removing worktree '{path}' is blocked by a file lock (attempt {attempt} of {MaxRemoveAttempts}): {FirstLine(ex.Message)} — retrying in {delayMs}ms");
				await Task.Delay(delayMs, ct).ConfigureAwait(false);
			}
		}
	}

	/// <summary>
	/// Removes a Weavie-owned worktree by clearing its tree ourselves (every entry except the junction-safe
	/// <c>.git</c> link) so git's removal runs against an empty tree, dodging the lock race, then removing only
	/// git's own admin record. If git still can't finalize, the remaining directory is deleted directly so it never leaks.
	/// </summary>
	private async Task RemoveOwnedWorktreeAsync(string path, string normalized, CancellationToken ct) {
		await ClearWorktreeContentsExceptGitAsync(normalized, ct).ConfigureAwait(false);

		try {
			// force: the just-emptied tree reads as dirty, but the caller already ran the dirty guard.
			await RemoveWorktreeWithRetryAsync(path, force: true, ct).ConfigureAwait(false);
		} catch (GitException ex) {
			Log?.Invoke($"git worktree remove still failed after clearing '{normalized}' ({FirstLine(ex.Message)}); deleting the remaining directory directly");
			await DeleteDirectoryWithRetryAsync(normalized, ct).ConfigureAwait(false);
		}
	}

	/// <summary>
	/// Deletes every entry inside <paramref name="dir"/> except its junction-safe <c>.git</c> link, with bounded
	/// retry for a brief Windows lock. Keeping <c>.git</c> leaves the path recognizable to <c>git worktree
	/// remove</c> while stripping the tree it would otherwise have to unlink and lock-race over.
	/// </summary>
	private async Task ClearWorktreeContentsExceptGitAsync(string dir, CancellationToken ct) {
		for (int attempt = 1; ; attempt++) {
			try {
				var root = new DirectoryInfo(dir);
				if (root.Exists) {
					foreach (var entry in root.EnumerateFileSystemInfos()) {
						if (string.Equals(entry.Name, ".git", StringComparison.Ordinal)) {
							continue; // keep .git so `git worktree remove` still recognizes the path
						}

						DeleteEntryNoFollow(entry);
					}
				}

				return;
			} catch (Exception ex) when (attempt < MaxRemoveAttempts && ex is IOException or UnauthorizedAccessException) {
				int delayMs = RemoveRetryDelaysMs[attempt - 1];
				Log?.Invoke($"clearing worktree '{dir}' is blocked (attempt {attempt} of {MaxRemoveAttempts}): {FirstLine(ex.Message)} — retrying in {delayMs}ms");
				await Task.Delay(delayMs, ct).ConfigureAwait(false);
			}
		}
	}

	private async Task DeleteDirectoryWithRetryAsync(string dir, CancellationToken ct) {
		string normalized = PathIdentity.Normalize(dir);
		// Defense in depth for a destructive op: callers already guard, but never delete outside the worktrees dir.
		if (!IsWithinWorktreesDir(normalized)) {
			throw new InvalidOperationException(
				$"Refusing to delete '{normalized}': it is not inside the managed worktrees directory '{_worktreesDir}'.");
		}

		for (int attempt = 1; ; attempt++) {
			try {
				var root = new DirectoryInfo(normalized);
				if (root.Exists) {
					DeleteEntryNoFollow(root);
				}

				return;
			} catch (Exception ex) when (attempt < MaxRemoveAttempts && ex is IOException or UnauthorizedAccessException) {
				int delayMs = RemoveRetryDelaysMs[attempt - 1];
				Log?.Invoke($"deleting worktree directory '{normalized}' is blocked (attempt {attempt} of {MaxRemoveAttempts}): {FirstLine(ex.Message)} — retrying in {delayMs}ms");
				await Task.Delay(delayMs, ct).ConfigureAwait(false);
			}
		}
	}

	// Junction-safe recursive delete. NEVER recurses through a reparse point (junction/symlink) — it's unlinked in
	// place, leaving its target untouched: a worktree's node_modules junction into the primary must not wipe the
	// primary. Read-only files (git's read-only object store) are cleared first so Delete doesn't fail.
	private static void DeleteEntryNoFollow(FileSystemInfo entry) {
		if (IsLink(entry)) {
			// Junction/symlink: Delete() unlinks the reparse point in place without touching its target.
			entry.Delete();
			return;
		}

		if (entry is DirectoryInfo dir) {
			foreach (var child in dir.EnumerateFileSystemInfos()) {
				DeleteEntryNoFollow(child);
			}

			dir.Delete(recursive: false);
			return;
		}

		if (entry.Attributes.HasFlag(FileAttributes.ReadOnly)) {
			entry.Attributes &= ~FileAttributes.ReadOnly;
		}

		entry.Delete();
	}

	// LinkTarget catches symlinks/junctions on every OS; the ReparsePoint attribute is the Windows belt-and-suspenders.
	private static bool IsLink(FileSystemInfo entry) =>
		entry.LinkTarget is not null || entry.Attributes.HasFlag(FileAttributes.ReparsePoint);

	/// <summary>True when Weavie created the checkout at <paramref name="path"/>: it has a record or sits in the managed dir.</summary>
	public bool Owns(string path) {
		string normalized = PathIdentity.Normalize(path);
		return Registry.FindByPath(normalized) is not null || IsWithinWorktreesDir(normalized);
	}

	// True when the path sits strictly inside the managed worktrees dir. The containment guard for manual deletion:
	// Weavie only places worktrees here, so a path inside it that git can't remove is safe to delete directly.
	private bool IsWithinWorktreesDir(string normalizedPath) =>
		// Strictly inside — never the worktrees dir itself, so this guard can't authorize deleting that root.
		!PathIdentity.Comparer.Equals(normalizedPath, PathIdentity.Normalize(_worktreesDir))
		&& PathBoundary.Contains(_worktreesDir, normalizedPath, PathIdentity.Comparison);

	// Whether git's failure is a transient OS file lock (worth retrying) rather than a real error; anything else is surfaced.
	private static bool IsTransientFileLock(GitException ex) =>
		FileLockPhrases.Any(p => ex.Message.Contains(p, StringComparison.OrdinalIgnoreCase));

	private static string FirstLine(string message) {
		int nl = message.IndexOfAny(['\r', '\n']);
		return nl < 0 ? message : message[..nl];
	}

	/// <summary>
	/// Drops registry rows whose worktree git no longer reports and returns a report plus post-reconcile statuses.
	/// Never deletes a worktree that still exists, nor runs a repo-wide <c>git worktree prune</c> (which could drop
	/// an unrelated worktree's record), so nothing with real work is touched.
	/// </summary>
	public async Task<WorktreeReconcileReport> ReconcileAsync(CancellationToken ct = default) {
		var statuses = await ListAsync(ct).ConfigureAwait(false);

		int pruned = 0;
		foreach (var status in statuses) {
			if (!status.Exists && Registry.FindByPath(status.Path) is not null) {
				Registry.Remove(PathIdentity.Normalize(status.Path));
				pruned++;
			}
		}

		int untracked = statuses.Count(s => s.IsUntracked);
		var after = pruned > 0 ? await ListAsync(ct).ConfigureAwait(false) : statuses;
		return new WorktreeReconcileReport {
			OrphansPruned = pruned,
			Untracked = untracked,
			Statuses = after,
		};
	}

	private string AllocatePath(string branch) {
		string slug = Slugify(branch);
		var taken = new HashSet<string>(Registry.Items.Select(r => PathIdentity.Normalize(r.Path)), PathIdentity.Comparer);
		string candidate = Path.Combine(_worktreesDir, slug);
		int suffix = 2;
		while (taken.Contains(PathIdentity.Normalize(candidate)) || Directory.Exists(candidate)) {
			candidate = Path.Combine(_worktreesDir, $"{slug}-{suffix}");
			suffix++;
		}

		return candidate;
	}

	private static string Slugify(string branch) {
		char[] chars = [.. branch.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '-')];
		string slug = new string(chars).Trim('-', '.');
		return slug.Length == 0 ? "session" : slug;
	}
}
