using System.Globalization;

namespace Weavie.Core.Git;

// The ref a whole-branch review compares with. Git has no notion of a parent branch, so this layers what is known:
// the user's own choice, the open PR's base, the parent Weavie recorded, git's reflog record (or the remote copy of
// it HEAD has merged most of), then the default branch.
public sealed partial class GitService {
	private const string CreatedFrom = "branch: Created from ";
	private const string MovingFrom = "checkout: moving from ";
	private const string ReflogFormat = "--format=%gd%x1f%gs";
	private const string ChosenBaseKey = "weavie-review-base";
	private const string ParentKey = "weavie-parent";
	private static readonly SemaphoreSlim ConfigWrites = new(1, 1);

	/// <summary>
	/// The ref HEAD's branch is reviewed against: the base the user chose for it, else
	/// <paramref name="pullRequestBase"/> (its open PR's base), else the branch it was created from — as Weavie
	/// recorded it, or git's reflog did — when that is another branch that forked from HEAD's history somewhere
	/// <paramref name="preferred"/> (the default branch) doesn't reach, else <paramref name="preferred"/>.
	/// </summary>
	public async Task<string> ResolveBranchBaseAsync(
		string directory, string preferred, string? pullRequestBase, CancellationToken ct = default) {
		ArgumentException.ThrowIfNullOrEmpty(directory);
		ArgumentException.ThrowIfNullOrEmpty(preferred);
		string? current = await GetCurrentBranchAsync(directory, ct).ConfigureAwait(false);
		return current is not null
			&& await ReadBranchConfigAsync(directory, current, ChosenBaseKey, ct).ConfigureAwait(false) is { } chosen
			&& await ResolveCommitAsync(directory, chosen, ct).ConfigureAwait(false) is not null
			? chosen
			: await ResolveDetectedBaseAsync(directory, current, preferred, pullRequestBase, ct).ConfigureAwait(false);
	}

	/// <summary>
	/// Remembers <paramref name="reference"/> as the base HEAD's branch is reviewed against when it names another
	/// branch; choosing the base Weavie would detect anyway forgets the choice, so the detected base keeps tracking.
	/// Answers whether the base HEAD's branch is reviewed against changed.
	/// </summary>
	public async Task<bool> ChooseBranchBaseAsync(
		string directory, string reference, string preferred, string? pullRequestBase, CancellationToken ct = default) {
		ArgumentException.ThrowIfNullOrEmpty(directory);
		ArgumentException.ThrowIfNullOrEmpty(reference);
		ArgumentException.ThrowIfNullOrEmpty(preferred);
		if (await GetCurrentBranchAsync(directory, ct).ConfigureAwait(false) is not { } current
			|| !await IsOtherBranchAsync(directory, current, reference, ct).ConfigureAwait(false)) {
			return false;
		}

		string before = await ResolveBranchBaseAsync(directory, preferred, pullRequestBase, ct).ConfigureAwait(false);
		string key = BranchConfigKey(current, ChosenBaseKey);
		if (reference == await ResolveDetectedBaseAsync(directory, current, preferred, pullRequestBase, ct).ConfigureAwait(false)) {
			var unset = await RunAsync(directory, ["config", "--local", "--unset", key], ct).ConfigureAwait(false);
			// Exit 5: nothing was chosen.
			if (unset.ExitCode is not (0 or 5)) {
				throw new GitException($"git config --unset {key} failed (exit {unset.ExitCode}): {unset.StdErr.Trim()}");
			}
		} else {
			await WriteBranchConfigAsync(directory, current, ChosenBaseKey, reference, ct).ConfigureAwait(false);
		}

		return reference != before;
	}

	/// <summary>
	/// The git operation under way: a rebase, <c>git am</c>, bisect (each detaches HEAD from its branch) or a merge
	/// stopped on conflicts, else a command holding the index lock while it rewrites the working tree.
	/// </summary>
	public async Task<GitOperation> ReadOperationAsync(string directory, CancellationToken ct = default) {
		ArgumentException.ThrowIfNullOrEmpty(directory);
		var paths = await RunCheckedAsync(directory, ["rev-parse", "--git-path", "index.lock", "--git-path", "rebase-merge",
			"--git-path", "rebase-apply", "--git-path", "BISECT_LOG", "--git-path", "MERGE_HEAD"], ct)
			.ConfigureAwait(false);
		bool[] exists = [.. Lines(paths.StdOut).Select(path => Path.Exists(Path.GetFullPath(path, directory)))];
		return exists.Skip(1).Any(stopped => stopped) ? GitOperation.Stopped : exists[0] ? GitOperation.Locked : GitOperation.None;
	}

	/// <summary>Records <paramref name="parent"/> as the branch <paramref name="branch"/> was created from.</summary>
	public async Task RecordParentBranchAsync(string directory, string branch, string parent, CancellationToken ct = default) {
		ArgumentException.ThrowIfNullOrEmpty(directory);
		ArgumentException.ThrowIfNullOrEmpty(branch);
		ArgumentException.ThrowIfNullOrEmpty(parent);
		await WriteBranchConfigAsync(directory, branch, ParentKey, parent, ct).ConfigureAwait(false);
	}

	private async Task<string> ResolveDetectedBaseAsync(
		string directory, string? current, string preferred, string? pullRequestBase, CancellationToken ct) {
		if (pullRequestBase is not null && await ResolveCommitAsync(directory, pullRequestBase, ct).ConfigureAwait(false) is not null) {
			return pullRequestBase;
		}

		if (current is null
			|| (await ReadBranchConfigAsync(directory, current, ParentKey, ct).ConfigureAwait(false)
				?? await ReadStartPointAsync(directory, current, ct).ConfigureAwait(false)) is not { } parent
			|| !await IsOtherBranchAsync(directory, current, parent, ct).ConfigureAwait(false)) {
			return preferred;
		}

		parent = await ClosestParentCopyAsync(directory, parent, ct).ConfigureAwait(false);
		// Both branches may have merged the default branch in, so any of their merge-bases off it marks the fork.
		var bases = await ReadAsync(directory, ["merge-base", "--all", parent, "HEAD"], ct).ConfigureAwait(false);
		// Exit 1: no common history.
		if (bases.ExitCode is not (0 or 1)) {
			throw new GitException($"git merge-base --all {parent} HEAD failed (exit {bases.ExitCode}): {bases.StdErr.Trim()}");
		}

		foreach (string fork in Lines(bases.StdOut)) {
			if (!await IsAncestorAsync(directory, fork, preferred, ct).ConfigureAwait(false)) {
				return parent;
			}
		}

		return preferred;
	}

	// The parent or a remote copy of it (refs/remotes/*/<parent>), whichever leaves HEAD the fewest commits of its own:
	// a stacked branch that merged its parent's remote copy past a stale local ref is compared with what it merged.
	private async Task<string> ClosestParentCopyAsync(string directory, string parent, CancellationToken ct) {
		var copies = await ReadCheckedAsync(
			directory, ["for-each-ref", "--format=%(refname:short)", $"{RemotesPrefix}*/{parent}"], ct).ConfigureAwait(false);
		string[] remotes = Lines(copies.StdOut);
		if (remotes.Length == 0) {
			return parent;
		}

		string closest = parent;
		long fewest = await CountOwnCommitsAsync(directory, parent, ct).ConfigureAwait(false);
		foreach (string copy in remotes) {
			long own = await CountOwnCommitsAsync(directory, copy, ct).ConfigureAwait(false);
			if (own < fewest) {
				(closest, fewest) = (copy, own);
			}
		}

		return closest;
	}

	private async Task<long> CountOwnCommitsAsync(string directory, string reference, CancellationToken ct) =>
		long.Parse((await ReadCheckedAsync(directory, ["rev-list", "--count", $"{reference}..HEAD", "--"], ct).ConfigureAwait(false))
			.StdOut.Trim(), CultureInfo.InvariantCulture);

	// Whether reference names a local or remote-tracking branch other than current or a remote copy of it.
	private async Task<bool> IsOtherBranchAsync(string directory, string current, string reference, CancellationToken ct) {
		if (reference.StartsWith('-')) {
			return false;
		}

		return TryParseRef(await FullRefNameAsync(directory, reference, ct).ConfigureAwait(false), out _, out string branch) && branch != current;
	}

	// The full name of the ref reference abbreviates (refs/remotes/origin/main), or empty for a commit or an unknown ref.
	private async Task<string> FullRefNameAsync(string directory, string reference, CancellationToken ct) =>
		(await ReadAsync(directory, ["rev-parse", "--verify", "--quiet", "--symbolic-full-name", reference], ct).ConfigureAwait(false)).StdOut.Trim();

	private async Task<string?> ReadBranchConfigAsync(string directory, string branch, string key, CancellationToken ct) {
		var result = await ReadAsync(directory, ["config", "--get", BranchConfigKey(branch, key)], ct).ConfigureAwait(false);
		// Only exit 1 means the key is unset.
		return result.ExitCode switch {
			0 => result.StdOut.Trim() is { Length: > 0 } value ? value : null,
			1 => null,
			_ => throw new GitException($"git config --get {BranchConfigKey(branch, key)} failed (exit {result.ExitCode}): {result.StdErr.Trim()}"),
		};
	}

	// Git fails a config write that finds the file locked, and a repo's sessions write their branches' settings at once.
	private static async Task WriteBranchConfigAsync(string directory, string branch, string key, string value, CancellationToken ct) {
		await ConfigWrites.WaitAsync(ct).ConfigureAwait(false);
		try {
			await RunCheckedAsync(directory, ["config", "--local", BranchConfigKey(branch, key), value], ct).ConfigureAwait(false);
		} finally {
			ConfigWrites.Release();
		}
	}

	// git config keeps a branch's settings in its own section, which `git branch -d`/`-m` delete and move with it.
	private static string BranchConfigKey(string branch, string key) => $"branch.{branch}.{key}";

	// The start point git recorded when the branch was created: its oldest reflog entry, or for a branch created from
	// HEAD, the branch HEAD moved away from when it first arrived on this branch after that.
	private async Task<string?> ReadStartPointAsync(string directory, string branch, CancellationToken ct) {
		var created = await ReadCheckedAsync(
			directory, ["reflog", "show", "--date=unix", ReflogFormat, HeadsPrefix + branch, "--"], ct).ConfigureAwait(false);
		if (Lines(created.StdOut).Select(ParseReflogEntry).LastOrDefault() is not { } creation
			|| !creation.Subject.StartsWith(CreatedFrom, StringComparison.Ordinal)) {
			return null;
		}

		string start = creation.Subject[CreatedFrom.Length..];
		if (start != "HEAD") {
			return start;
		}

		string arrival = " to " + branch;
		var moves = await ReadCheckedAsync(
			directory,
			["log", "--walk-reflogs", "--date=unix", ReflogFormat, "--fixed-strings", $"--grep-reflog={arrival}", "HEAD", "--"],
			ct).ConfigureAwait(false);
		var first = Lines(moves.StdOut).Select(ParseReflogEntry).LastOrDefault(entry => entry is { } move
			&& move.Time >= creation.Time
			&& move.Subject.StartsWith(MovingFrom, StringComparison.Ordinal)
			&& move.Subject.EndsWith(arrival, StringComparison.Ordinal));
		return first?.Subject[MovingFrom.Length..^arrival.Length];
	}

	// "<ref>@{<unix time>}<US><subject>", as ReflogFormat prints an entry with --date=unix.
	private static ReflogEntry? ParseReflogEntry(string line) {
		int open = line.IndexOf("@{", StringComparison.Ordinal);
		int close = open < 0 ? -1 : line.IndexOf("}\x1f", open, StringComparison.Ordinal);
		return close >= 0 && long.TryParse(line[(open + 2)..close], CultureInfo.InvariantCulture, out long time)
			? new ReflogEntry(time, line[(close + 2)..])
			: null;
	}

	private async Task<bool> IsAncestorAsync(string directory, string ancestor, string descendant, CancellationToken ct) {
		var result = await ReadAsync(directory, ["merge-base", "--is-ancestor", ancestor, descendant], ct).ConfigureAwait(false);
		return result.ExitCode switch {
			0 => true,
			1 => false,
			_ => throw new GitException($"git merge-base --is-ancestor failed (exit {result.ExitCode}): {result.StdErr.Trim()}"),
		};
	}

	private static string[] Lines(string output) =>
		output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

	private sealed record ReflogEntry(long Time, string Subject);
}
