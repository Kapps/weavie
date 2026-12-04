using System.Diagnostics;
using System.Globalization;
using System.Text;
using Weavie.Core.Diagnostics;
using Weavie.Core.FileSystem;
using Weavie.Core.Processes;

namespace Weavie.Core.Git;

/// <summary>
/// <see cref="IGitService"/> backed by the <c>git</c> executable on <c>PATH</c>. Each call spawns a
/// short-lived <c>git</c> process (a transient one-shot helper, exempt from <c>ProcessSupervisor</c>),
/// captures stdout/stderr, and throws <see cref="GitException"/> when a required command fails.
/// </summary>
public sealed partial class GitService : IGitService {
	private const string HeadsPrefix = "refs/heads/";
	private const string RemotesPrefix = "refs/remotes/";

	// A read-only dirty probe: `--no-optional-locks` refreshes the index in-core instead of taking
	// `.git/index.lock`, so this background/footer probe can never collide with a concurrent `git diff` or
	// `git add` on the same repo (the index-lock race behind the diff-against CI flakes).
	private static readonly string[] PorcelainStatusArgs = ["--no-optional-locks", "status", "--porcelain"];
	private static readonly string[] PorcelainStatusZArgs = ["--no-optional-locks", "status", "--porcelain", "-z"];

	/// <inheritdoc/>
	public async Task<bool> IsRepositoryAsync(string directory, CancellationToken ct = default) {
		ArgumentException.ThrowIfNullOrEmpty(directory);
		var result = await RunAsync(directory, ["rev-parse", "--is-inside-work-tree"], ct).ConfigureAwait(false);
		return result.ExitCode == 0 && result.StdOut.Trim() == "true";
	}

	/// <inheritdoc/>
	public async Task<string?> FindToplevelAsync(string directory, CancellationToken ct = default) {
		ArgumentException.ThrowIfNullOrEmpty(directory);
		// git answers for linked worktrees and `.git`-file checkouts, which walking for a `.git` directory does not.
		var result = await RunAsync(directory, ["rev-parse", "--show-toplevel"], ct).ConfigureAwait(false);
		string toplevel = result.StdOut.Trim();
		return result.ExitCode == 0 && toplevel.Length > 0 ? Path.GetFullPath(toplevel) : null;
	}

	/// <inheritdoc/>
	public async Task<string> GetHeadCommitAsync(string directory, CancellationToken ct = default) {
		ArgumentException.ThrowIfNullOrEmpty(directory);
		var result = await ReadCheckedAsync(directory, ["rev-parse", "HEAD"], ct).ConfigureAwait(false);
		return result.StdOut.Trim();
	}

	/// <inheritdoc/>
	public async Task<string?> GetCurrentBranchAsync(string directory, CancellationToken ct = default) {
		ArgumentException.ThrowIfNullOrEmpty(directory);
		var result = await ReadCheckedAsync(directory, ["rev-parse", "--abbrev-ref", "HEAD"], ct).ConfigureAwait(false);
		string branch = result.StdOut.Trim();
		return branch is "HEAD" or "" ? null : branch;
	}

	/// <inheritdoc/>
	public async Task<bool> BranchExistsAsync(string directory, string branch, CancellationToken ct = default) {
		ArgumentException.ThrowIfNullOrEmpty(directory);
		ArgumentException.ThrowIfNullOrEmpty(branch);
		var result = await ReadAsync(directory, ["rev-parse", "--verify", "--quiet", HeadsPrefix + branch], ct).ConfigureAwait(false);
		return result.ExitCode == 0;
	}

	/// <inheritdoc/>
	public async Task<IReadOnlyList<string>> ListBranchesAsync(string directory, CancellationToken ct = default) =>
		[.. (await ListParsedRefsAsync(directory, ct).ConfigureAwait(false)).Select(r => r.Branch).Distinct(StringComparer.Ordinal)];

	/// <inheritdoc/>
	public async Task<IReadOnlyList<string>> ListRemotesAsync(string directory, CancellationToken ct = default) {
		ArgumentException.ThrowIfNullOrEmpty(directory);
		return SplitLines((await RunCheckedAsync(directory, ["remote"], ct).ConfigureAwait(false)).StdOut);
	}

	/// <inheritdoc/>
	public Task<string> GetCheckoutDefaultRemoteAsync(string directory, CancellationToken ct = default) {
		ArgumentException.ThrowIfNullOrEmpty(directory);
		return GetConfigAsync(directory, "checkout.defaultRemote", ct);
	}

	private static string[] SplitLines(string output) =>
		output.Replace("\r", "", StringComparison.Ordinal).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

	// One for-each-ref over both scopes: heads sort before remotes ("h" < "r"), so every listing is local-first.
	private static async Task<List<(string Remote, string Branch)>> ListParsedRefsAsync(string directory, CancellationToken ct) {
		ArgumentException.ThrowIfNullOrEmpty(directory);
		var result = await RunCheckedAsync(directory, ["for-each-ref", "--format=%(refname)", "refs/heads", "refs/remotes"], ct).ConfigureAwait(false);
		List<(string Remote, string Branch)> refs = [];
		foreach (string line in SplitLines(result.StdOut)) {
			if (TryParseRef(line, out string remote, out string branch)) {
				refs.Add((remote, branch));
			}
		}

		return refs;
	}

	/// <inheritdoc/>
	public async Task<RecentBranches> ListRecentBranchesAsync(
		string directory,
		int limit,
		CancellationToken ct = default) {
		ArgumentException.ThrowIfNullOrEmpty(directory);
		ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
		string authorEmail = await GetAuthorEmailAsync(directory, ct).ConfigureAwait(false);
		var result = await RunCheckedAsync(directory, [
			"for-each-ref",
			"--sort=-committerdate",
			"--format=%(refname)%09%(authoremail)",
			"refs/heads",
			"refs/remotes",
		], ct).ConfigureAwait(false);
		return ParseRecentBranches(result.StdOut, authorEmail, limit);
	}

	/// <summary>
	/// Splits <c>%(refname)%09%(authoremail)</c> lines into the branches <paramref name="authorEmail"/> wrote and
	/// the rest, keeping up to <paramref name="limit"/> of each in the order git listed them. A remote-tracking ref
	/// teaches the same convention as a local one, so it contributes its branch name without the remote.
	/// </summary>
	public static RecentBranches ParseRecentBranches(string refLines, string authorEmail, int limit) {
		List<string> mine = [];
		List<string> others = [];
		var seen = new HashSet<string>(StringComparer.Ordinal);
		foreach (string line in SplitLines(refLines)) {
			int tab = line.IndexOf('\t', StringComparison.Ordinal);
			if (tab < 0 || !TryParseRef(line[..tab], out _, out string branch) || !seen.Add(branch)) {
				continue;
			}

			// The tip commit's author is the only per-branch identity one for-each-ref pass exposes, so a branch
			// forked but never committed on reads as its base commit's author.
			string email = line[(tab + 1)..].Trim('<', '>');
			var group = authorEmail.Length > 0 && email.Equals(authorEmail, StringComparison.OrdinalIgnoreCase)
				? mine
				: others;
			if (group.Count < limit) {
				group.Add(branch);
			}
		}

		return new RecentBranches(authorEmail, mine, others);
	}

	// refs/heads/x → ("", "x"); refs/remotes/origin/x → ("origin", "x"). A remote's symbolic HEAD is an alias rather
	// than a branch; a real branch ending in HEAD (origin/feature/HEAD) keeps its deeper path and stays.
	private static bool TryParseRef(string refName, out string remote, out string branch) {
		remote = string.Empty;
		branch = string.Empty;
		if (refName.StartsWith(HeadsPrefix, StringComparison.Ordinal)) {
			branch = refName[HeadsPrefix.Length..];
			return branch.Length > 0;
		}

		if (!refName.StartsWith(RemotesPrefix, StringComparison.Ordinal)) {
			return false;
		}

		int slash = refName.IndexOf('/', RemotesPrefix.Length);
		if (slash < 0) {
			return false;
		}

		remote = refName[RemotesPrefix.Length..slash];
		branch = refName[(slash + 1)..];
		return branch.Length > 0 && branch != "HEAD";
	}

	private static Task<string> GetAuthorEmailAsync(string directory, CancellationToken ct) => GetConfigAsync(directory, "user.email", ct);

	private static async Task<string> GetConfigAsync(string directory, string key, CancellationToken ct) {
		var result = await RunAsync(directory, ["config", "--get", key], ct).ConfigureAwait(false);
		// Only exit 1 means the key is unset — a fact about the repository. Any other failure is a real one.
		return result.ExitCode switch {
			0 => result.StdOut.Trim(),
			1 => string.Empty,
			_ => throw new GitException(
				$"git config --get {key} failed (exit {result.ExitCode}): {result.StdErr.Trim()}"),
		};
	}

	/// <inheritdoc/>
	public async Task<IReadOnlyList<string>> ListRefsAsync(string directory, CancellationToken ct = default) =>
		[.. (await ListParsedRefsAsync(directory, ct).ConfigureAwait(false)).Select(r => r.Remote.Length == 0 ? r.Branch : r.Remote + "/" + r.Branch)];

	/// <summary>
	/// Whether <paramref name="name"/> is a syntactically valid git branch name — a subset of
	/// <c>git check-ref-format</c>'s rules. Applied at the trust boundary before a (web-supplied) name reaches
	/// <c>git</c>, so it can't be parsed as an option (a leading <c>-</c>) or a malformed ref. The
	/// <c>ArgumentList</c> launch already rules out shell injection; this closes option/ref smuggling.
	/// </summary>
	public static bool IsValidBranchName(string name) {
		if (string.IsNullOrEmpty(name) || name.Length > 255) {
			return false;
		}

		if (name[0] is '-' or '.' or '/' || name[^1] is '/' or '.') {
			return false;
		}

		if (name == "@"
			|| name.EndsWith(".lock", StringComparison.Ordinal)
			|| name.Contains("..", StringComparison.Ordinal)
			|| name.Contains("//", StringComparison.Ordinal)
			|| name.Contains("@{", StringComparison.Ordinal)) {
			return false;
		}

		foreach (char c in name) {
			// Control chars + space, DEL, and git's ref-illegal set ~ ^ : ? * [ \.
			if (c <= ' ' || c == '\x7f' || "~^:?*[\\".Contains(c, StringComparison.Ordinal)) {
				return false;
			}
		}

		return true;
	}

	/// <summary>True when Git authoritatively accepts <paramref name="name"/> as a branch name.</summary>
	public async Task<bool> IsValidBranchNameAsync(string directory, string name, CancellationToken ct = default) {
		ArgumentException.ThrowIfNullOrEmpty(directory);
		ArgumentNullException.ThrowIfNull(name);
		if (!IsValidBranchName(name)) {
			return false;
		}

		var result = await RunAsync(directory, ["check-ref-format", "--branch", name], ct).ConfigureAwait(false);
		return result.ExitCode == 0;
	}

	/// <inheritdoc/>
	public async Task<string?> ResolveDefaultBranchAsync(string directory, CancellationToken ct = default) {
		ArgumentException.ThrowIfNullOrEmpty(directory);
		var origin = await ReadAsync(directory, ["symbolic-ref", "--quiet", "--short", "refs/remotes/origin/HEAD"], ct).ConfigureAwait(false);
		if (origin.ExitCode == 0) {
			string head = origin.StdOut.Trim();
			int slash = head.IndexOf('/');
			string name = slash >= 0 ? head[(slash + 1)..] : head;
			if (name.Length > 0) {
				return name;
			}
		}

		string[] candidates = ["main", "master"];
		foreach (string candidate in candidates) {
			if (await BranchExistsAsync(directory, candidate, ct).ConfigureAwait(false)) {
				return candidate;
			}
		}

		return null;
	}

	/// <inheritdoc/>
	public async Task<IReadOnlyList<GitWorktree>> ListWorktreesAsync(string directory, CancellationToken ct = default) {
		ArgumentException.ThrowIfNullOrEmpty(directory);
		var result = await RunCheckedAsync(directory, ["worktree", "list", "--porcelain"], ct).ConfigureAwait(false);
		return ParsePorcelainList(result.StdOut);
	}

	/// <inheritdoc/>
	public async Task AddWorktreeAsync(string repositoryDirectory, string worktreePath, string newBranch, string baseRef, CancellationToken ct = default) {
		ArgumentException.ThrowIfNullOrEmpty(repositoryDirectory);
		ArgumentException.ThrowIfNullOrEmpty(worktreePath);
		ArgumentException.ThrowIfNullOrEmpty(newBranch);
		ArgumentException.ThrowIfNullOrEmpty(baseRef);
		EnsureParentDirectory(worktreePath);
		await RunCheckedAsync(repositoryDirectory, ["worktree", "add", "-b", newBranch, worktreePath, baseRef], ct).ConfigureAwait(false);
	}

	/// <inheritdoc/>
	public async Task AttachWorktreeAsync(string repositoryDirectory, string worktreePath, string branch, CancellationToken ct = default) {
		ArgumentException.ThrowIfNullOrEmpty(repositoryDirectory);
		ArgumentException.ThrowIfNullOrEmpty(worktreePath);
		ArgumentException.ThrowIfNullOrEmpty(branch);
		EnsureParentDirectory(worktreePath);
		// No -b: check out the existing branch, so HEAD attaches to it and commits land there.
		await RunCheckedAsync(repositoryDirectory, ["worktree", "add", worktreePath, branch], ct).ConfigureAwait(false);
	}

	/// <inheritdoc/>
	public async Task RemoveWorktreeAsync(string repositoryDirectory, string worktreePath, bool force, CancellationToken ct = default) {
		ArgumentException.ThrowIfNullOrEmpty(repositoryDirectory);
		ArgumentException.ThrowIfNullOrEmpty(worktreePath);
		// core.longpaths=true lets git's recursive delete handle paths past Windows' 260-char limit (e.g. a
		// deep pnpm node_modules) that otherwise fail with "Filename too long"; a no-op elsewhere.
		string[] args = force
			? ["-c", "core.longpaths=true", "worktree", "remove", "--force", worktreePath]
			: ["-c", "core.longpaths=true", "worktree", "remove", worktreePath];
		await RunCheckedAsync(repositoryDirectory, args, ct).ConfigureAwait(false);
	}

	/// <inheritdoc/>
	public async Task<bool> HasUncommittedChangesAsync(string worktreeDirectory, CancellationToken ct = default) {
		ArgumentException.ThrowIfNullOrEmpty(worktreeDirectory);
		var result = await RunCheckedAsync(worktreeDirectory, PorcelainStatusArgs, ct).ConfigureAwait(false);
		return result.StdOut.Trim().Length > 0;
	}

	/// <inheritdoc/>
	public async Task<GitStatusSummary> GetStatusSummaryAsync(string worktreeDirectory, CancellationToken ct = default) {
		ArgumentException.ThrowIfNullOrEmpty(worktreeDirectory);
		var result = await RunCheckedAsync(
			worktreeDirectory,
			["--no-optional-locks", "status", "--porcelain=v2", "--branch"],
			ct).ConfigureAwait(false);
		return ParseStatusSummary(result.StdOut);
	}

	/// <inheritdoc/>
	public async Task<GitDiffLineCounts> GetHeadDiffLineCountsAsync(string worktreeDirectory, CancellationToken ct = default) {
		ArgumentException.ThrowIfNullOrEmpty(worktreeDirectory);
		var changes = await DiffWorktreeAsync(worktreeDirectory, "HEAD", ct).ConfigureAwait(false);
		return new GitDiffLineCounts(changes.Sum(change => change.Added), changes.Sum(change => change.Removed));
	}

	/// <inheritdoc/>
	public async Task<WorktreeChangeStatus> GetChangeStateAsync(string worktreeDirectory, CancellationToken ct = default) {
		ArgumentException.ThrowIfNullOrEmpty(worktreeDirectory);
		// -z NUL-separates entries and drops C-style path quoting. A rename/copy is followed by its bare source
		// path, which is consumed with the status record rather than surfaced as a second changed file.
		var result = await RunCheckedAsync(worktreeDirectory, PorcelainStatusZArgs, ct).ConfigureAwait(false);
		string[] entries = result.StdOut.Split('\0', StringSplitOptions.RemoveEmptyEntries);
		var tracked = new List<string>();
		var untracked = new List<string>();
		for (int i = 0; i < entries.Length; i++) {
			string entry = entries[i];
			if (entry.StartsWith("?? ", StringComparison.Ordinal)) {
				untracked.Add(entry[3..]);
			} else {
				tracked.Add(entry[3..]);
				if (entry[0] is 'R' or 'C' || entry[1] is 'R' or 'C') {
					i++;
				}
			}
		}

		var state = tracked.Count > 0 ? WorktreeChangeState.Modified
			: untracked.Count > 0 ? WorktreeChangeState.UntrackedOnly
			: WorktreeChangeState.Clean;
		return new WorktreeChangeStatus(state, tracked, untracked);
	}

	/// <inheritdoc/>
	public async Task DeleteBranchAsync(string repositoryDirectory, string branch, bool force, CancellationToken ct = default) {
		ArgumentException.ThrowIfNullOrEmpty(repositoryDirectory);
		ArgumentException.ThrowIfNullOrEmpty(branch);
		await RunCheckedAsync(repositoryDirectory, ["branch", force ? "-D" : "-d", branch], ct).ConfigureAwait(false);
	}

	/// <inheritdoc/>
	public async Task FetchCommitAsync(string repositoryDirectory, string remote, string sha, CancellationToken ct = default) {
		ArgumentException.ThrowIfNullOrEmpty(repositoryDirectory);
		ArgumentException.ThrowIfNullOrEmpty(remote);
		if (!IsCommitSha(sha)) {
			throw new GitException($"'{sha}' isn't a commit sha.");
		}

		if (await ResolveCommitAsync(repositoryDirectory, sha, ct).ConfigureAwait(false) is null) {
			await RunCheckedAsync(repositoryDirectory, ["fetch", "--no-write-fetch-head", remote, sha], ct).ConfigureAwait(false);
		}
	}

	/// <inheritdoc/>
	public async Task FetchBranchAsync(string repositoryDirectory, string remote, string branch, CancellationToken ct = default) {
		ArgumentException.ThrowIfNullOrEmpty(repositoryDirectory);
		ArgumentException.ThrowIfNullOrEmpty(remote);
		if (!IsValidBranchName(branch)) {
			throw new GitException($"'{branch}' isn't a branch name.");
		}

		await RunCheckedAsync(repositoryDirectory,
			["fetch", "--no-write-fetch-head", "--", remote, $"+refs/heads/{branch}:refs/remotes/{remote}/{branch}"], ct).ConfigureAwait(false);
	}

	/// <inheritdoc/>
	public async Task<string?> RemoteBranchCommitAsync(string repositoryDirectory, string remote, string branch, CancellationToken ct = default) {
		ArgumentException.ThrowIfNullOrEmpty(repositoryDirectory);
		ArgumentException.ThrowIfNullOrEmpty(remote);
		ArgumentException.ThrowIfNullOrEmpty(branch);
		var result = await RunCheckedAsync(repositoryDirectory, ["ls-remote", "--", remote, HeadsPrefix + branch], ct).ConfigureAwait(false);
		// ls-remote matches the pattern against ref-name tails, so only the row naming exactly this ref counts.
		string suffix = "\t" + HeadsPrefix + branch;
		return SplitLines(result.StdOut).FirstOrDefault(row => row.EndsWith(suffix, StringComparison.Ordinal))?[..^suffix.Length];
	}

	/// <inheritdoc/>
	public async Task CreateBranchAsync(string repositoryDirectory, string branch, string sha, CancellationToken ct = default) {
		ArgumentException.ThrowIfNullOrEmpty(repositoryDirectory);
		if (!IsValidBranchName(branch) || !IsCommitSha(sha)) {
			throw new GitException($"Can't create branch '{branch}' at '{sha}'.");
		}

		await RunCheckedAsync(repositoryDirectory, ["branch", branch, sha], ct).ConfigureAwait(false);
	}

	/// <inheritdoc/>
	public async Task<string?> GetRemoteUrlAsync(string repositoryDirectory, string remote, CancellationToken ct = default) {
		ArgumentException.ThrowIfNullOrEmpty(repositoryDirectory);
		ArgumentException.ThrowIfNullOrEmpty(remote);
		// `config --get remote.<x>.url` is the *configured* URL (what identifies the repo); `git remote get-url`
		// would instead apply any insteadOf rewrite, returning the transport URL rather than the github.com one.
		var result = await RunAsync(repositoryDirectory, ["config", "--get", $"remote.{remote}.url"], ct).ConfigureAwait(false);
		if (result.ExitCode != 0) {
			return null;
		}

		string url = result.StdOut.Trim();
		return url.Length == 0 ? null : url;
	}

	/// <inheritdoc/>
	public async Task<string?> MergeBaseAsync(string repositoryDirectory, string a, string b, CancellationToken ct = default) {
		ArgumentException.ThrowIfNullOrEmpty(repositoryDirectory);
		ArgumentException.ThrowIfNullOrEmpty(a);
		ArgumentException.ThrowIfNullOrEmpty(b);
		var result = await ReadAsync(repositoryDirectory, ["merge-base", a, b], ct).ConfigureAwait(false);
		if (result.ExitCode != 0) {
			return null;
		}

		string sha = result.StdOut.Trim();
		return sha.Length == 0 ? null : sha;
	}

	/// <inheritdoc/>
	public async Task<string?> ResolveCommitAsync(string repositoryDirectory, string reference, CancellationToken ct = default) {
		ArgumentException.ThrowIfNullOrEmpty(repositoryDirectory);
		ArgumentException.ThrowIfNullOrEmpty(reference);
		// The trust-boundary check for a web-supplied ref: never let it be read as an option. (--end-of-options
		// would also cover it, but rejecting here keeps the guarantee independent of the git version.)
		if (reference.StartsWith('-')) {
			return null;
		}

		// ^{commit} peels tags to commits, so any commit-ish resolves to what a diff can use.
		var result = await ReadAsync(repositoryDirectory, ["rev-parse", "--verify", "--quiet", $"{reference}^{{commit}}"], ct).ConfigureAwait(false);
		if (result.ExitCode != 0) {
			return null;
		}

		string sha = result.StdOut.Trim();
		return sha.Length == 0 ? null : sha;
	}

	/// <inheritdoc/>
	public async Task<IReadOnlyList<DiffFileChange>> DiffWorktreeAsync(string repositoryDirectory, string baseRef, CancellationToken ct = default) {
		ArgumentException.ThrowIfNullOrEmpty(repositoryDirectory);
		ArgumentException.ThrowIfNullOrEmpty(baseRef);
		// No second ref ⇒ diff against the working tree, so uncommitted edits are included (unlike DiffRefsAsync).
		var result = await RunCheckedAsync(repositoryDirectory, ["diff", "--numstat", "--no-renames", baseRef, "--"], ct).ConfigureAwait(false);
		var changes = new List<DiffFileChange>(ParseNumstat(result.StdOut));
		await AppendUntrackedChangesAsync(repositoryDirectory, changes, ct).ConfigureAwait(false);
		return [.. changes.OrderBy(c => c.Path, StringComparer.Ordinal)];
	}

	private async Task AppendUntrackedChangesAsync(
		string repositoryDirectory,
		List<DiffFileChange> changes,
		CancellationToken ct) {
		// `git diff` skips untracked files, but to a user a brand-new file IS an uncommitted change — surface
		// each (gitignore honored) as all-added rather than silently absent from the review.
		var untracked = await RunCheckedAsync(repositoryDirectory, ["ls-files", "--others", "--exclude-standard", "-z"], ct).ConfigureAwait(false);
		foreach (string path in untracked.StdOut.Split('\0', StringSplitOptions.RemoveEmptyEntries)) {
			changes.Add(new DiffFileChange { Path = path, Added = CountLines(Path.Combine(repositoryDirectory, path)), Removed = 0 });
		}
	}

	// The added-line count for an untracked file (display-only, mirroring numstat); 0 when it vanished mid-read.
	private static int CountLines(string absolutePath) {
		try {
			return File.ReadLines(absolutePath).Count();
		} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
			return 0;
		}
	}

	/// <inheritdoc/>
	public async Task<IReadOnlySet<string>> FindIgnoredAsync(string directory, IReadOnlyList<string> paths, CancellationToken ct = default) {
		ArgumentException.ThrowIfNullOrEmpty(directory);
		ArgumentNullException.ThrowIfNull(paths);
		if (paths.Count == 0) return new HashSet<string>();
		string root = Path.GetFullPath(directory);
		var queries = paths.Select(path => (Path: path, Query: IgnoreQueryPath(root, path))).ToList();
		// Exit 1 means nothing matched; -z with --stdin keeps any path name intact both ways.
		var result = await RunAsync(directory, ["check-ignore", "-z", "--stdin"],
			string.Join('\0', queries.Select(query => query.Query).Distinct(StringComparer.Ordinal)), ct).ConfigureAwait(false);
		if (result.ExitCode is not (0 or 1)) {
			if (IsNotRepository(result)) return new HashSet<string>();
			throw new GitException($"git check-ignore failed (exit {result.ExitCode}): {result.StdErr.Trim()}");
		}

		var ignored = result.StdOut.Split('\0', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
		return queries.Where(query => ignored.Contains(query.Query)).Select(query => query.Path).ToHashSet(StringComparer.Ordinal);
	}

	// Git refuses pathspecs past a symlink or inside a nested repository; the entry at that boundary decides for
	// everything beneath it.
	private static string IgnoreQueryPath(string root, string path) {
		string relative = Path.GetRelativePath(root, Path.GetFullPath(path));
		if (Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)) {
			throw new ArgumentException($"'{path}' is outside '{root}'.", nameof(path));
		}

		string current = root;
		foreach (string segment in relative.Split(Path.DirectorySeparatorChar)[..^1]) {
			current = Path.Combine(current, segment);
			if (new DirectoryInfo(current).LinkTarget is not null || Path.Exists(Path.Combine(current, ".git"))) return current;
		}

		return path;
	}

	/// <inheritdoc/>
	public async Task<IReadOnlyList<DiffFileChange>> DiffRefsAsync(string repositoryDirectory, string fromRef, string toRef, CancellationToken ct = default) {
		ArgumentException.ThrowIfNullOrEmpty(repositoryDirectory);
		ArgumentException.ThrowIfNullOrEmpty(fromRef);
		ArgumentException.ThrowIfNullOrEmpty(toRef);
		// --no-renames keeps each line a simple "added\tremoved\tpath"; "--" ends options so refs can't be misread.
		var result = await RunCheckedAsync(repositoryDirectory, ["diff", "--numstat", "--no-renames", fromRef, toRef, "--"], ct).ConfigureAwait(false);
		return ParseNumstat(result.StdOut);
	}

	/// <inheritdoc/>
	public async Task<IReadOnlyList<GitFileSnapshot>> ReadFilesAtRefsAsync(
		string repositoryDirectory,
		IReadOnlyList<(string Reference, string Path)> files,
		CancellationToken ct = default) {
		ArgumentException.ThrowIfNullOrEmpty(repositoryDirectory);
		ArgumentNullException.ThrowIfNull(files);
		if (files.Count == 0) return [];
		if (files.Any(file => file.Reference.Length == 0 || file.Path.Length == 0 || $"{file.Reference}{file.Path}".IndexOfAny(['\n', '\r']) >= 0))
			throw new ArgumentException("Each file needs a reference and a path on one line.", nameof(files));
		var result = await RunAsync(repositoryDirectory, ["cat-file", "--batch"],
			string.Concat(files.Select(file => $"{file.Reference}:{file.Path}\n")), ct).ConfigureAwait(false);
		if (result.ExitCode != 0) throw new GitException($"git cat-file --batch failed (exit {result.ExitCode}): {result.StdErr.Trim()}");
		return ParseCatFileBatch(result.StdOutBytes, files.Count);
	}

	// Per object, "<oid> <type> <size>" then its bytes, or "<name> missing". Anything but a blob (a missing path, a
	// directory, a submodule) is absent.
	private static IReadOnlyList<GitFileSnapshot> ParseCatFileBatch(byte[] output, int count) {
		ArgumentNullException.ThrowIfNull(output);
		var snapshots = new List<GitFileSnapshot>(count);
		int position = 0;
		while (snapshots.Count < count) {
			int end = Array.IndexOf(output, (byte)'\n', position);
			if (end < 0) throw new GitException("git cat-file --batch ended before answering every file.");
			string line = Encoding.UTF8.GetString(output, position, end - position);
			position = end + 1;
			if (line.EndsWith(" missing", StringComparison.Ordinal)) {
				snapshots.Add(new GitFileSnapshot(false, string.Empty));
				continue;
			}

			string[] header = line.Split(' ');
			if (header.Length != 3 || !int.TryParse(header[2], CultureInfo.InvariantCulture, out int size) || size > output.Length - position)
				throw new GitException($"git cat-file --batch answered '{line}'.");

			snapshots.Add(header[1] == "blob"
				? new GitFileSnapshot(true, ProcessOutput.Decode(output, position, size))
				: new GitFileSnapshot(false, string.Empty));
			position += size + 1;
		}

		return snapshots;
	}

	/// <summary>
	/// Tracked files, non-ignored untracked files, and non-ignored directories as workspace-relative paths.
	/// Directory entries end in a slash, including empty directories needed for filesystem observation.
	/// Returns <c>null</c> only when <paramref name="directory"/> isn't a git repository. Git launch failures
	/// throw <see cref="GitException"/> so callers never mistake a broken inventory for a non-repository.
	/// </summary>
	public Task<IReadOnlyList<string>?> ListWorkspacePathsAsync(string directory, CancellationToken ct = default) {
		ArgumentException.ThrowIfNullOrEmpty(directory);
		return ListPathspecsAsync(directory, [], ct);
	}

	/// <summary>
	/// <see cref="ListWorkspacePathsAsync(string, CancellationToken)"/> restricted to the entries at or beneath
	/// <paramref name="scope"/> and <paramref name="ignorableScope"/> (absolute paths inside
	/// <paramref name="directory"/>). Ignorable paths git ignores cost one <c>git check-ignore</c> and are never
	/// listed; a scope too long for one command line lists everything.
	/// </summary>
	public async Task<IReadOnlyList<string>?> ListWorkspacePathsAsync(
		string directory,
		IReadOnlyCollection<string> scope,
		IReadOnlyCollection<string> ignorableScope,
		CancellationToken ct = default) {
		ArgumentException.ThrowIfNullOrEmpty(directory);
		ArgumentNullException.ThrowIfNull(scope);
		ArgumentNullException.ThrowIfNull(ignorableScope);
		string root = Path.GetFullPath(directory);
		string[] queries = [.. ignorableScope.Select(path => IgnoreQueryPath(root, path)).Distinct(PathIdentity.Comparer)];
		var ignored = await FindIgnoredAsync(directory, queries, ct).ConfigureAwait(false);
		string[] pathspecs = [.. queries
			.Where(query => !ignored.Contains(query))
			.Concat(scope)
			.Distinct(PathIdentity.Comparer)
			.Select(query => Path.GetRelativePath(root, query).Replace(Path.DirectorySeparatorChar, '/'))
			// Git never lists its own directory, so changes inside it need no listing at all.
			.Where(relative => relative != ".git" && !relative.StartsWith(".git/", StringComparison.Ordinal))
			.Select(relative => ":(literal)" + relative)];
		if (pathspecs.Length == 0) return [];
		return await ListPathspecsAsync(directory, pathspecs.Sum(spec => spec.Length) > MaxScopedPathspecChars ? [] : pathspecs, ct)
			.ConfigureAwait(false);
	}

	// Windows caps a command line at 32K characters; a larger scope is cheaper as one full listing anyway.
	private const int MaxScopedPathspecChars = 16_000;

	private async Task<IReadOnlyList<string>?> ListPathspecsAsync(string directory, string[] scope, CancellationToken ct) {
		// -z keeps names with newlines safe; --exclude-standard applies the ignore rules; --cached is the
		// tracked set and --others adds untracked-but-not-ignored files (so a brand-new file still opens).
		var result = await RunAsync(directory, ["ls-files", "--cached", "--others", "--exclude-standard", "-z", "--", .. scope], ct).ConfigureAwait(false);
		if (result.ExitCode == 0) {
			var paths = result.StdOut.Split('\0', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
			// Empty non-ignored directories carry no files, so the listing above can't reveal them; git only
			// exposes them via `--directory`, which collapses each fully-untracked subtree to its shallowest
			// root. One level is peeled off per pass, scoped to just the roots found so far (never a repo-wide
			// rescan) and batched into a single `git` call per pass regardless of how many roots are pending.
			var frontier = await ListUntrackedDirectoriesAsync(directory, scope, ct).ConfigureAwait(false);
			while (frontier is { Count: > 0 }) {
				frontier.RemoveWhere(nested => !paths.Add(nested));
				string[] pathspecs = [.. frontier.Select(root => ":(glob)" + EscapeGlobPathspec(root) + "*/")];
				frontier = pathspecs.Length == 0 ? [] : await ListUntrackedDirectoriesAsync(directory, pathspecs, ct).ConfigureAwait(false);
			}

			// The directory stopped being a repository between two of these calls.
			return frontier is null ? null : [.. paths];
		}

		if (IsNotRepository(result)) {
			return null;
		}

		throw new GitException($"git ls-files failed (exit {result.ExitCode}): {result.StdErr.Trim()}");
	}

	// One level of untracked, non-ignored directories: unscoped (the whole worktree) when pathspecs is empty,
	// or scoped to exactly the given pathspecs when not. Null when the directory is not a repository.
	private async Task<HashSet<string>?> ListUntrackedDirectoriesAsync(string directory, string[] pathspecs, CancellationToken ct) {
		var result = await RunAsync(directory, ["ls-files", "--others", "--directory", "--exclude-standard", "-z", "--", .. pathspecs], ct).ConfigureAwait(false);
		if (result.ExitCode != 0) {
			return IsNotRepository(result)
				? null
				: throw new GitException($"git ls-files failed (exit {result.ExitCode}): {result.StdErr.Trim()}");
		}

		return [.. result.StdOut.Split('\0', StringSplitOptions.RemoveEmptyEntries).Where(path => path.EndsWith('/'))];
	}

	private static readonly char[] GlobPathspecMetacharacters = ['\\', '?', '*', '['];

	// Backslash-escapes fnmatch metacharacters so a directory name git just reported is matched back literally
	// under `:(glob)` rather than reinterpreted as a wildcard (e.g. a folder literally named "[wip]").
	private static string EscapeGlobPathspec(string pathSegment) {
		if (pathSegment.IndexOfAny(GlobPathspecMetacharacters) < 0) {
			return pathSegment;
		}

		var escaped = new StringBuilder(pathSegment.Length + 4);
		foreach (char c in pathSegment) {
			if (Array.IndexOf(GlobPathspecMetacharacters, c) >= 0) escaped.Append('\\');
			escaped.Append(c);
		}

		return escaped.ToString();
	}

	/// <summary>
	/// Searches the worktree's file contents for <paramref name="query"/> under <paramref name="options"/> across
	/// tracked + untracked-but-not-ignored files, skipping binaries. An empty query returns no matches without
	/// running git. Results are capped (<see cref="GitGrep.MatchCap"/>) with <see cref="GrepResult.Truncated"/>
	/// set. A bad query (e.g. an invalid regex) throws <see cref="GitException"/> carrying git's message.
	/// </summary>
	public async Task<GrepResult> GrepAsync(string worktreeDirectory, string query, GrepOptions options, CancellationToken ct = default) {
		ArgumentException.ThrowIfNullOrEmpty(worktreeDirectory);
		ArgumentNullException.ThrowIfNull(query);
		ArgumentNullException.ThrowIfNull(options);
		if (query.Length == 0) {
			return new GrepResult { Matches = [], Truncated = false };
		}

		var result = await RunAsync(worktreeDirectory, GitGrep.BuildArgs(query, options), ct).ConfigureAwait(false);
		if (result.ExitCode is not (0 or 1)) { // exit 1 = no matches
			throw new GitException($"git grep failed (exit {result.ExitCode}): {result.StdErr.Trim()}");
		}

		return GitGrep.Parse(result.StdOut, GitGrep.MatchCap);
	}

	/// <summary>Parses <c>git diff --numstat</c> output ("added\tremoved\tpath" per line; binary files report "-"). Pure, for tests.</summary>
	public static IReadOnlyList<DiffFileChange> ParseNumstat(string numstat) {
		ArgumentNullException.ThrowIfNull(numstat);
		var result = new List<DiffFileChange>();
		foreach (string raw in numstat.Replace("\r", "", StringComparison.Ordinal).Split('\n', StringSplitOptions.RemoveEmptyEntries)) {
			string[] parts = raw.Split('\t');
			if (parts.Length < 3) {
				continue;
			}

			result.Add(new DiffFileChange {
				Path = parts[2].Trim(),
				Added = int.TryParse(parts[0], out int added) ? added : 0,
				Removed = int.TryParse(parts[1], out int removed) ? removed : 0,
			});
		}

		return result;
	}

	/// <summary>Parses the branch header and dirty state from <c>git status --porcelain=v2 --branch</c>.</summary>
	public static GitStatusSummary ParseStatusSummary(string porcelain) {
		ArgumentNullException.ThrowIfNull(porcelain);
		string? branch = null;
		bool dirty = false;
		foreach (string line in porcelain.Replace("\r", "", StringComparison.Ordinal)
			.Split('\n', StringSplitOptions.RemoveEmptyEntries)) {
			const string headPrefix = "# branch.head ";
			if (line.StartsWith(headPrefix, StringComparison.Ordinal)) {
				string head = line[headPrefix.Length..];
				branch = head == "(detached)" ? null : head;
			} else if (!line.StartsWith("# ", StringComparison.Ordinal)) {
				dirty = true;
			}
		}

		return new GitStatusSummary(branch, dirty);
	}

	/// <summary>
	/// Parses <c>git worktree list --porcelain</c> output into <see cref="GitWorktree"/> entries — each a
	/// block of <c>key value</c> lines separated by blank lines, each path in the platform's own spelling (git writes
	/// <c>C:/…</c> on Windows). Pure, so it's testable without a repository.
	/// </summary>
	public static IReadOnlyList<GitWorktree> ParsePorcelainList(string porcelain) {
		ArgumentNullException.ThrowIfNull(porcelain);
		var result = new List<GitWorktree>();
		string? path = null;
		string? head = null;
		string? branch = null;
		bool bare = false;
		bool detached = false;
		bool locked = false;
		bool prunable = false;

		void Flush() {
			if (path is not null) {
				result.Add(new GitWorktree {
					Path = path,
					Head = head,
					Branch = branch,
					IsBare = bare,
					IsDetached = detached,
					IsLocked = locked,
					IsPrunable = prunable,
				});
			}

			path = null;
			head = null;
			branch = null;
			bare = false;
			detached = false;
			locked = false;
			prunable = false;
		}

		foreach (string raw in porcelain.Split('\n')) {
			string line = raw.TrimEnd('\r');
			if (line.Length == 0) {
				Flush();
				continue;
			}

			int space = line.IndexOf(' ');
			string key = space < 0 ? line : line[..space];
			string value = space < 0 ? string.Empty : line[(space + 1)..];
			switch (key) {
				case "worktree":
					Flush();
					path = Path.GetFullPath(value);
					break;
				case "HEAD":
					head = value;
					break;
				case "branch":
					branch = value.StartsWith(HeadsPrefix, StringComparison.Ordinal) ? value[HeadsPrefix.Length..] : value;
					break;
				case "bare":
					bare = true;
					break;
				case "detached":
					detached = true;
					break;
				case "locked":
					locked = true;
					break;
				case "prunable":
					prunable = true;
					break;
				default:
					break;
			}
		}

		Flush();
		return result;
	}

	// git worktree add creates the leaf directory but not missing parents — ensure the root exists.
	private static void EnsureParentDirectory(string worktreePath) {
		string? parent = Path.GetDirectoryName(worktreePath);
		if (!string.IsNullOrEmpty(parent)) {
			Directory.CreateDirectory(parent);
		}
	}

	// Git 2.56 words a `.git` file whose target is gone differently from every other non-repository.
	private static bool IsNotRepository(ProcessCaptureResult result) =>
		result.StdErr.Contains("not a git repository", StringComparison.OrdinalIgnoreCase)
		|| result.StdErr.Contains("gitfile does not point to a valid repository", StringComparison.OrdinalIgnoreCase);

	private static async Task<ProcessCaptureResult> RunCheckedAsync(
		string workingDirectory, IReadOnlyList<string> args, CancellationToken ct) =>
		Checked(await RunAsync(workingDirectory, args, ct).ConfigureAwait(false), args);

	private static ProcessCaptureResult Checked(ProcessCaptureResult result, IReadOnlyList<string> args) =>
		result.ExitCode == 0
			? result
			: throw new GitException($"git {string.Join(' ', args)} failed (exit {result.ExitCode}): {result.StdErr.Trim()}");

	private static Task<ProcessCaptureResult> RunAsync(
		string workingDirectory, IReadOnlyList<string> args, CancellationToken ct) =>
		RunAsync(workingDirectory, args, string.Empty, ct);

	private static async Task<ProcessCaptureResult> RunAsync(
		string workingDirectory, IReadOnlyList<string> args, string standardInput, CancellationToken ct) {
		if (!Directory.Exists(workingDirectory)) {
			throw new GitException($"Git working directory does not exist: {workingDirectory}");
		}

		long started = Stopwatch.GetTimestamp();
		var result = await ProcessCapture.RunAsync(
			new ProcessCaptureRequest {
				FileName = "git",
				Arguments = args,
				WorkingDirectory = workingDirectory,
				StandardInput = standardInput,
				Environment = new Dictionary<string, string>(StringComparer.Ordinal) {
					["LC_ALL"] = "C",
					["GIT_TERMINAL_PROMPT"] = "0", // Weavie owns no terminal to answer a prompt on.
				},
			},
			ct).ConfigureAwait(false);
		SlowOperationLog.Report($"git {string.Join(' ', args)} (in {workingDirectory})", started);
		// Weavie cannot work without git, so a missing or unrunnable one is fatal wherever it is asked for.
		if (result.StartFailure is { } failure) {
			throw new GitException($"Unable to start 'git' from '{workingDirectory}': {failure.Message}", failure);
		}

		return result;
	}
}
