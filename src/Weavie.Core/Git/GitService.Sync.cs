using System.Globalization;

namespace Weavie.Core.Git;

// Bringing a branch up to date with its remote: fetching the branch a review compares with, and moving a pull
// request's branch to the pull request's head without dropping anything only this checkout has.
public sealed partial class GitService {
	private const string PullRequestHeadKey = "weavie-pr-head";

	// Longer than any healthy fetch of one ref, and shorter than the deadline of a message waiting on it.
	private static readonly TimeSpan FetchTimeout = TimeSpan.FromSeconds(20);

	/// <summary>Runs <paramref name="fetch"/> from <paramref name="remote"/>, failing it once it outlasts a healthy one.</summary>
	public static async Task WithinFetchTimeoutAsync(string remote, Func<CancellationToken, Task> fetch, CancellationToken ct) {
		ArgumentException.ThrowIfNullOrEmpty(remote);
		ArgumentNullException.ThrowIfNull(fetch);
		using var bounded = CancellationTokenSource.CreateLinkedTokenSource(ct);
		bounded.CancelAfter(FetchTimeout);
		try {
			await fetch(bounded.Token).ConfigureAwait(false);
		} catch (OperationCanceledException ex) when (!ct.IsCancellationRequested) {
			throw new GitException($"fetching from {remote} took over {FetchTimeout.TotalSeconds:0} seconds.", ex);
		}
	}

	private static Task FetchAsync(string directory, string[] args, CancellationToken ct) =>
		RunForPersonAsync(directory, ["fetch", "--no-write-fetch-head", .. args], ct);

	/// <summary>Clones <paramref name="origin"/> into a new folder of <paramref name="parent"/> named after the repo, and returns it.</summary>
	public static async Task<string> CloneAsync(string origin, string parent, CancellationToken ct) {
		ArgumentException.ThrowIfNullOrEmpty(origin);
		ArgumentException.ThrowIfNullOrEmpty(parent);
		string name = RepoOrigin.FolderName(origin);
		await RunForPersonAsync(parent, ["clone", "--quiet", "--", origin, name], ct).ConfigureAwait(false);
		return Path.Combine(parent, name);
	}

	// A person reads why it failed, so it says what git said and not how git was run.
	private static async Task RunForPersonAsync(string directory, IReadOnlyList<string> args, CancellationToken ct) {
		var result = await RunAsync(directory, args, ct).ConfigureAwait(false);
		if (result.ExitCode != 0) {
			string reason = result.StdErr.Trim();
			throw new GitException(reason.StartsWith("fatal: ", StringComparison.Ordinal) ? reason["fatal: ".Length..] : reason);
		}
	}

	/// <summary>The remote branch <paramref name="reference"/> tracks, or null when it names anything else.</summary>
	public async Task<RemoteBranch?> RemoteTrackingBranchAsync(string directory, string reference, CancellationToken ct = default) {
		ArgumentException.ThrowIfNullOrEmpty(directory);
		ArgumentException.ThrowIfNullOrEmpty(reference);
		return !reference.StartsWith('-')
			&& TryParseRef(await FullRefNameAsync(directory, reference, ct).ConfigureAwait(false), out string remote, out string branch)
			&& remote.Length > 0
			? new RemoteBranch(remote, branch)
			: null;
	}

	/// <summary>What <paramref name="directory"/> has checked out, read in one step so the branch and commit belong together.</summary>
	public async Task<GitCheckout> ReadCheckoutAsync(string directory, CancellationToken ct = default) {
		ArgumentException.ThrowIfNullOrEmpty(directory);
		var result = await ReadCheckedAsync(directory, ["rev-parse", "HEAD", "--abbrev-ref", "HEAD"], ct).ConfigureAwait(false);
		string[] lines = result.StdOut.Trim().Split('\n', StringSplitOptions.TrimEntries);
		return new GitCheckout(lines[1] == "HEAD" ? null : lines[1], lines[0]);
	}

	/// <summary>
	/// How <paramref name="branch"/>, at its commit <paramref name="tip"/>, stands against its pull request's
	/// <paramref name="head"/>, which must be fetched. What Weavie last recorded as on the pull request is neither new
	/// there nor the branch's own, so a branch rewritten here isn't behind and one the author force-pushed can still be
	/// pulled.
	/// </summary>
	public async Task<PullRequestStanding> CompareWithPullRequestAsync(string directory, string branch, string tip, string head, CancellationToken ct = default) {
		ArgumentException.ThrowIfNullOrEmpty(directory);
		RequireBranchAndCommit(branch, tip);
		RequireBranchAndCommit(branch, head);
		var (ahead, behind) = await CountSidesAsync(directory, [$"{tip}...{head}"], ct).ConfigureAwait(false);
		if (ahead == 0 || await ReadBranchConfigAsync(directory, branch, PullRequestHeadKey, ct).ConfigureAwait(false) is not { } recorded) {
			return new PullRequestStanding(behind, ahead, false);
		}

		if (recorded == head) {
			return new PullRequestStanding(0, ahead, false);
		}

		if (await ResolveCommitAsync(directory, recorded, ct).ConfigureAwait(false) is null) {
			return new PullRequestStanding(behind, ahead, false);
		}

		var (own, added) = await CountSidesAsync(directory, [$"{tip}...{head}", $"^{recorded}"], ct).ConfigureAwait(false);
		return new PullRequestStanding(added, own, !await IsAncestorAsync(directory, recorded, head, ct).ConfigureAwait(false));
	}

	// Each side's commits; a merge counts once, without what it brought in.
	private static async Task<(int Left, int Right)> CountSidesAsync(string directory, string[] range, CancellationToken ct) {
		var counts = await RunCheckedAsync(
			directory, ["rev-list", "--left-right", "--count", "--first-parent", .. range, "--"], ct).ConfigureAwait(false);
		int[] sides = [.. counts.StdOut.Split('\t').Select(side => int.Parse(side, CultureInfo.InvariantCulture))];
		return (sides[0], sides[1]);
	}

	/// <summary>
	/// Remembers that every commit <paramref name="branch"/> has, up to <paramref name="commit"/>, is on its pull
	/// request, so a later force-push is told apart from commits made here.
	/// </summary>
	public async Task RecordPullRequestHeadAsync(string directory, string branch, string commit, CancellationToken ct = default) {
		ArgumentException.ThrowIfNullOrEmpty(directory);
		RequireBranchAndCommit(branch, commit);
		if (await ReadBranchConfigAsync(directory, branch, PullRequestHeadKey, ct).ConfigureAwait(false) != commit) {
			await WriteBranchConfigAsync(directory, branch, PullRequestHeadKey, commit, ct).ConfigureAwait(false);
		}
	}

	/// <summary>
	/// Moves the checked-out branch and its files to <paramref name="commit"/>: a fast-forward, or for a
	/// <paramref name="forcePushed"/> pull request a reset. Git refuses either rather than overwrite uncommitted work.
	/// </summary>
	public async Task MoveCheckoutAsync(string worktreeDirectory, string commit, bool forcePushed, CancellationToken ct = default) {
		ArgumentException.ThrowIfNullOrEmpty(worktreeDirectory);
		if (!IsCommitSha(commit)) {
			throw new GitException($"'{commit}' isn't a commit sha.");
		}

		string[] move = forcePushed ? ["reset", "--keep", commit] : ["merge", "--ff-only", "--no-autostash", commit];
		var result = await RunAsync(worktreeDirectory, move, ct).ConfigureAwait(false);
		if (result.ExitCode == 0) {
			return;
		}

		// Git names the files in its way differently per command, so they are asked for rather than parsed.
		var incoming = await DiffRefsAsync(worktreeDirectory, "HEAD", commit, ct).ConfigureAwait(false);
		var edited = await GetChangeStateAsync(worktreeDirectory, ct).ConfigureAwait(false);
		string[] blocking = [.. incoming.Select(change => change.Path).Intersect([.. edited.TrackedFiles, .. edited.UntrackedFiles], StringComparer.Ordinal)];
		throw new GitException(blocking.Length > 0
			? $"it changes files with uncommitted edits: {string.Join(", ", blocking)}. Commit or stash them first."
			: result.StdErr.Trim());
	}

	/// <summary>Points <paramref name="branch"/> at <paramref name="commit"/>; git refuses while any worktree has it checked out.</summary>
	public async Task MoveBranchAsync(string repositoryDirectory, string branch, string commit, CancellationToken ct = default) {
		ArgumentException.ThrowIfNullOrEmpty(repositoryDirectory);
		RequireBranchAndCommit(branch, commit);
		await RunCheckedAsync(repositoryDirectory, ["branch", "--force", branch, commit], ct).ConfigureAwait(false);
	}

	private static void RequireBranchAndCommit(string branch, string commit) {
		if (!IsValidBranchName(branch) || !IsCommitSha(commit)) {
			throw new GitException($"'{branch}' and '{commit}' aren't a branch and a commit sha.");
		}
	}
}

/// <summary>A branch of a remote, as its remote-tracking ref names it.</summary>
public sealed record RemoteBranch(string Remote, string Branch);

/// <summary>What a worktree has checked out.</summary>
/// <param name="Branch">The branch, or null when <c>HEAD</c> is detached.</param>
/// <param name="Commit">The commit <c>HEAD</c> resolves to.</param>
public sealed record GitCheckout(string? Branch, string Commit);

/// <summary>How a local branch stands against its pull request's head.</summary>
/// <param name="Behind">The pull request's commits the branch lacks.</param>
/// <param name="Own">The branch's commits the pull request never had.</param>
/// <param name="ForcePushed">Whether the pull request dropped commits the branch had from it.</param>
public sealed record PullRequestStanding(int Behind, int Own, bool ForcePushed) {
	/// <summary>Whether the pull request has something this branch lacks.</summary>
	public bool OutOfDate => Behind > 0 || ForcePushed;

	/// <summary>Whether the branch can move to the pull request's head and lose nothing.</summary>
	public bool CanPull => OutOfDate && Own == 0;
}
