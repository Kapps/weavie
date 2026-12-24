namespace Weavie.Core.Git;

/// <summary>
/// How dirty a worktree is, for escalating a delete confirmation. A worktree with both tracked changes
/// and untracked files reports <see cref="Modified"/>.
/// </summary>
public enum WorktreeChangeState {
	/// <summary>Clean working tree — deleting the worktree loses nothing uncommitted.</summary>
	Clean,

	/// <summary>Only untracked files would be deleted with the worktree.</summary>
	UntrackedOnly,

	/// <summary>Tracked changes (modified/staged/deleted) would be lost; possibly untracked files too.</summary>
	Modified,
}

/// <summary>
/// A worktree's change classification plus the tracked and untracked changes a delete would discard — so the
/// confirm can name the first few of them.
/// </summary>
/// <param name="State">How dirty the worktree is.</param>
/// <param name="TrackedFiles">Repo-relative paths with tracked changes, path-ordered.</param>
/// <param name="UntrackedFiles">Repo-relative paths of the untracked files, path-ordered.</param>
public sealed record WorktreeChangeStatus(
	WorktreeChangeState State,
	IReadOnlyList<string> TrackedFiles,
	IReadOnlyList<string> UntrackedFiles);

/// <summary>The added and removed lines in the complete working-tree review against HEAD.</summary>
/// <param name="Added">Lines added relative to HEAD.</param>
/// <param name="Removed">Lines removed relative to HEAD.</param>
public sealed record GitDiffLineCounts(int Added, int Removed);

/// <summary>
/// Recent branches seen from the configured author's perspective, so branch-naming conventions can be learned from
/// the user's own history rather than the whole team's.
/// </summary>
/// <param name="AuthorEmail">The repository's configured <c>user.email</c>, or an empty string when unset.</param>
/// <param name="Mine">Branches whose tip commit <paramref name="AuthorEmail"/> wrote, newest first.</param>
/// <param name="Others">The remaining branches, newest first.</param>
public sealed record RecentBranches(string AuthorEmail, IReadOnlyList<string> Mine, IReadOnlyList<string> Others);

/// <summary>The branch and dirty state reported by one porcelain-v2 Git status probe.</summary>
/// <param name="Branch">The checked-out branch, or null when HEAD is detached.</param>
/// <param name="Dirty">Whether Git reports any tracked or untracked worktree change.</param>
public sealed record GitStatusSummary(string? Branch, bool Dirty);

/// <summary>A file's content and existence at one Git ref, preserving the empty-file/absent distinction.</summary>
/// <param name="Exists">Whether the path exists at the ref.</param>
/// <param name="Content">The decoded text, empty for an absent file and null for a binary blob.</param>
public sealed record GitFileSnapshot(bool Exists, string? Content);

/// <summary>
/// The git operations Weavie's worktree-per-session feature needs, behind an interface so the worktree
/// manager can be unit-tested against a fake. The real <see cref="GitService"/> shells out to <c>git</c>.
/// All methods throw <see cref="GitException"/> on unexpected failures rather than returning a default.
/// </summary>
public interface IGitService {
	/// <summary>True when <paramref name="directory"/> is inside a git work tree.</summary>
	Task<bool> IsRepositoryAsync(string directory, CancellationToken ct = default);

	/// <summary>The root of the worktree containing <paramref name="directory"/>, or null when it is in none.</summary>
	Task<string?> FindToplevelAsync(string directory, CancellationToken ct = default);

	/// <summary>The full commit SHA that <c>HEAD</c> resolves to in <paramref name="directory"/>.</summary>
	Task<string> GetHeadCommitAsync(string directory, CancellationToken ct = default);

	/// <summary>The short branch name checked out in <paramref name="directory"/>, or <c>null</c> when detached.</summary>
	Task<string?> GetCurrentBranchAsync(string directory, CancellationToken ct = default);

	/// <summary>True when a local branch named <paramref name="branch"/> exists.</summary>
	Task<bool> BranchExistsAsync(string directory, string branch, CancellationToken ct = default);

	/// <summary>
	/// The branch names a session can open — local first, then those only a fetched remote has — each once and
	/// without its remote.
	/// </summary>
	Task<IReadOnlyList<string>> ListBranchesAsync(string directory, CancellationToken ct = default);

	/// <summary>The names of the configured remotes (<c>git remote</c>).</summary>
	Task<IReadOnlyList<string>> ListRemotesAsync(string directory, CancellationToken ct = default);

	/// <summary>Git's <c>checkout.defaultRemote</c>, the remote that wins when several hold a branch; empty when unset.</summary>
	Task<string> GetCheckoutDefaultRemoteAsync(string directory, CancellationToken ct = default);

	/// <summary>
	/// Up to <paramref name="limit"/> branch names per group — local and remote-tracking, each name once — ordered
	/// by their tip's committer date and split by whether the configured identity authored that tip.
	/// </summary>
	Task<RecentBranches> ListRecentBranchesAsync(string directory, int limit, CancellationToken ct = default);

	/// <summary>
	/// Every ref a diff can name — local branches then remote-tracking branches (e.g. <c>main</c>,
	/// <c>origin/main</c>), minus each remote's symbolic <c>HEAD</c>. Unlike <see cref="ListBranchesAsync"/>
	/// this is a diff target, not a checkout target, so a remote branch keeps its remote.
	/// </summary>
	Task<IReadOnlyList<string>> ListRefsAsync(string directory, CancellationToken ct = default);

	/// <summary>
	/// The repository's default branch — <c>origin/HEAD</c>'s target if set, else <c>main</c> or
	/// <c>master</c> if present, else <c>null</c>. The "branch off main" base.
	/// </summary>
	Task<string?> ResolveDefaultBranchAsync(string directory, CancellationToken ct = default);

	/// <summary>All worktrees linked to the repository containing <paramref name="directory"/>.</summary>
	Task<IReadOnlyList<GitWorktree>> ListWorktreesAsync(string directory, CancellationToken ct = default);

	/// <summary>
	/// Creates a new worktree at <paramref name="worktreePath"/> on a new branch <paramref name="newBranch"/>
	/// started from <paramref name="baseRef"/> (<c>git worktree add -b</c>). Throws if the branch already
	/// exists or is checked out elsewhere.
	/// </summary>
	Task AddWorktreeAsync(string repositoryDirectory, string worktreePath, string newBranch, string baseRef, CancellationToken ct = default);

	/// <summary>
	/// Creates a worktree at <paramref name="worktreePath"/> checked out on the existing branch
	/// <paramref name="branch"/>, so commits flow onto it. Throws if the branch doesn't exist or is
	/// already checked out in another worktree.
	/// </summary>
	Task AttachWorktreeAsync(string repositoryDirectory, string worktreePath, string branch, CancellationToken ct = default);

	/// <summary>
	/// Removes the worktree at <paramref name="worktreePath"/>. When <paramref name="force"/> is false git
	/// refuses a dirty tree; the manager checks first so it can warn the user before forcing.
	/// </summary>
	Task RemoveWorktreeAsync(string repositoryDirectory, string worktreePath, bool force, CancellationToken ct = default);

	/// <summary>True when <paramref name="worktreeDirectory"/> has uncommitted changes (tracked or untracked).</summary>
	Task<bool> HasUncommittedChangesAsync(string worktreeDirectory, CancellationToken ct = default);

	/// <summary>The checked-out branch and dirty state from one porcelain-v2 status probe.</summary>
	Task<GitStatusSummary> GetStatusSummaryAsync(string worktreeDirectory, CancellationToken ct = default);

	/// <summary>
	/// Working-tree line totals against HEAD: Git numstat for staged/unstaged tracked changes plus all-added
	/// untracked text files from Git's ignore-aware file list. Links and binary files contribute no untracked
	/// lines. Throws when HEAD cannot be diffed.
	/// </summary>
	Task<GitDiffLineCounts> GetHeadDiffLineCountsAsync(string worktreeDirectory, CancellationToken ct = default);

	/// <summary>
	/// Classifies <paramref name="worktreeDirectory"/>'s working tree (clean / untracked-only / modified) and
	/// lists its tracked and untracked changes, so a delete confirm can name what it would discard.
	/// </summary>
	Task<WorktreeChangeStatus> GetChangeStateAsync(string worktreeDirectory, CancellationToken ct = default);

	/// <summary>Deletes the local branch <paramref name="branch"/> (<c>-d</c>, or <c>-D</c> when <paramref name="force"/>).</summary>
	Task DeleteBranchAsync(string repositoryDirectory, string branch, bool force, CancellationToken ct = default);

	/// <summary>
	/// Ensures commit <paramref name="sha"/> is local, fetching it from <paramref name="remote"/> by sha when it isn't.
	/// Moves no ref: sessions share one ref store, and racing fetches of a branch name make git reject the loser.
	/// </summary>
	Task FetchCommitAsync(string repositoryDirectory, string remote, string sha, CancellationToken ct = default);

	/// <summary>Fetches <paramref name="branch"/> from <paramref name="remote"/> into its remote-tracking ref.</summary>
	Task FetchBranchAsync(string repositoryDirectory, string remote, string branch, CancellationToken ct = default);

	/// <summary>The commit <paramref name="branch"/> points at on <paramref name="remote"/> (<c>git ls-remote</c>), or <c>null</c> when it has none.</summary>
	Task<string?> RemoteBranchCommitAsync(string repositoryDirectory, string remote, string branch, CancellationToken ct = default);

	/// <summary>Creates local <paramref name="branch"/> at commit <paramref name="sha"/>.</summary>
	Task CreateBranchAsync(string repositoryDirectory, string branch, string sha, CancellationToken ct = default);

	/// <summary>The configured URL of <paramref name="remote"/> (<c>git remote get-url</c>), or <c>null</c> when it has none.</summary>
	Task<string?> GetRemoteUrlAsync(string repositoryDirectory, string remote, CancellationToken ct = default);

	/// <summary>The merge-base (common ancestor) commit of <paramref name="a"/> and <paramref name="b"/>, or <c>null</c> when they share none.</summary>
	Task<string?> MergeBaseAsync(string repositoryDirectory, string a, string b, CancellationToken ct = default);

	/// <summary>
	/// Resolves <paramref name="reference"/> (a branch, tag, commit, or expression like <c>HEAD^</c>) to a full
	/// commit SHA (<c>git rev-parse --verify &lt;ref&gt;^{commit}</c>), or <c>null</c> when it names no commit here.
	/// Safe for web-supplied input: a name that could read as an option resolves to <c>null</c>, never reaches git.
	/// </summary>
	Task<string?> ResolveCommitAsync(string repositoryDirectory, string reference, CancellationToken ct = default);

	/// <summary>
	/// Which of <paramref name="paths"/> (absolute, inside <paramref name="directory"/>'s worktree) git ignores
	/// (<c>git check-ignore</c>): tracked files never are, and a path beneath a symlink or nested repository follows
	/// that entry. Empty outside a repository.
	/// </summary>
	Task<IReadOnlySet<string>> FindIgnoredAsync(string directory, IReadOnlyList<string> paths, CancellationToken ct = default);

	/// <summary>
	/// The files that differ between <paramref name="baseRef"/> and the working tree — <c>git diff &lt;base&gt;</c>
	/// plus untracked-but-not-ignored files (all-added) — with added/removed line counts, path-ordered. The
	/// changed-file list for a "diff against" review.
	/// </summary>
	Task<IReadOnlyList<DiffFileChange>> DiffWorktreeAsync(string repositoryDirectory, string baseRef, CancellationToken ct = default);

	/// <summary>
	/// The files changed between <paramref name="fromRef"/> and <paramref name="toRef"/> (<c>git diff --numstat</c>),
	/// each with its added/removed line counts — the changed-file list for a PR's diff walk.
	/// </summary>
	Task<IReadOnlyList<DiffFileChange>> DiffRefsAsync(string repositoryDirectory, string fromRef, string toRef, CancellationToken ct = default);

	/// <summary>
	/// The contents and existence of each repository-relative path at its reference, in order, read through one
	/// <c>git cat-file --batch</c> — the diff baselines for a review.
	/// </summary>
	Task<IReadOnlyList<GitFileSnapshot>> ReadFilesAtRefsAsync(
		string repositoryDirectory,
		IReadOnlyList<(string Reference, string Path)> files,
		CancellationToken ct = default);

	/// <summary>
	/// Blames <paramref name="path"/> (worktree-relative) against the working tree, so lines edited but not yet
	/// committed come back as <see cref="BlameCommit.Uncommitted"/> rather than attributed to whoever wrote them last.
	/// </summary>
	Task<GitBlame> BlameFileAsync(string worktreeDirectory, string path, CancellationToken ct = default);

	/// <summary>
	/// Up to <paramref name="limit"/> commits that changed <paramref name="path"/>, newest first, following the
	/// file across renames — the "other commits that changed this file" list.
	/// </summary>
	Task<IReadOnlyList<GitCommit>> LogFileAsync(string worktreeDirectory, string path, int limit, CancellationToken ct = default);

	/// <summary>Every commit reachable from <paramref name="to"/> but not <paramref name="from"/>, newest first.</summary>
	Task<IReadOnlyList<GitCommit>> LogRangeAsync(string worktreeDirectory, string from, string to, CancellationToken ct = default);

	/// <summary>
	/// Up to <paramref name="limit"/> commits that changed lines <paramref name="startLine"/>–<paramref name="endLine"/>
	/// of <paramref name="path"/> (<c>git log -L</c>), newest first — the "other commits that changed this line" list.
	/// Git follows the range back through each rewrite, so each result also carries where the line sat in that
	/// commit, which is what <see cref="CommitHunkAsync"/> needs to show the change around it.
	/// <para>
	/// The traversal starts at <paramref name="startCommit"/> and the line numbers must be that commit's, as
	/// <see cref="BlameFileAsync"/> reports them. Line numbers from the working tree do not address the same line
	/// in <c>HEAD</c> once a file has uncommitted line-count changes. Throws when it isn't a full commit sha.
	/// </para>
	/// </summary>
	Task<IReadOnlyList<GitLineCommit>> LogLinesAsync(
		string worktreeDirectory,
		string startCommit,
		string path,
		int startLine,
		int endLine,
		int limit,
		CancellationToken ct = default);

	/// <summary>
	/// The one hunk of <paramref name="commit"/>'s diff to <paramref name="path"/> that covers
	/// <paramref name="line"/> (numbered as of that commit), or <c>null</c> when the commit didn't change that line.
	/// Throws when <paramref name="commit"/> isn't a full commit sha.
	/// </summary>
	Task<GitDiffHunk?> CommitHunkAsync(
		string worktreeDirectory,
		string commit,
		string path,
		int line,
		CancellationToken ct = default);
}
