using System.Threading.Channels;
using Weavie.Core.FileSystem;

namespace Weavie.Hosting;

/// <summary>Invalidates Git status when one worktree's index, HEAD, or refs change.</summary>
internal sealed class GitMetadataWatcher {
	private readonly Channel<Exception> _failures = Channel.CreateUnbounded<Exception>(
		new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
	private readonly IReadOnlyList<FileSystemWatcher> _watchers;
	private readonly Action<Exception> _onFailure;
	private string? _currentRef;

	public GitMetadataWatcher(
		SessionTaskScope background,
		string worktree,
		Action<bool> invalidate,
		Action remotesMoved,
		Action released,
		Action<Exception> onFailure) {
		ArgumentNullException.ThrowIfNull(background);
		ArgumentException.ThrowIfNullOrEmpty(worktree);
		ArgumentNullException.ThrowIfNull(invalidate);
		ArgumentNullException.ThrowIfNull(onFailure);

		_onFailure = onFailure;
		_watchers = CreateWatchers(worktree, invalidate, remotesMoved, released);
		_ = background.Run(RunAsync);
	}

	private async Task RunAsync(CancellationToken ct) {
		try {
			var failure = new IOException(
				"Git metadata watching failed.",
				await _failures.Reader.ReadAsync(ct).ConfigureAwait(false));
			_onFailure(failure);
			throw failure;
		} finally {
			foreach (var watcher in _watchers) {
				watcher.Dispose();
			}
		}
	}

	// invalidate(true) when HEAD or the branch it names may have moved; false for an index-only change.
	private IReadOnlyList<FileSystemWatcher> CreateWatchers(
		string worktree, Action<bool> invalidate, Action remotesMoved, Action released) {
		string dotGit = Path.Combine(worktree, ".git");
		if (!Directory.Exists(dotGit) && !File.Exists(dotGit)) {
			return [];
		}

		string gitDirectory = Directory.Exists(dotGit)
			? dotGit
			: ResolvePointer(dotGit, "gitdir:", worktree);
		string commonDirectory = File.Exists(Path.Combine(gitDirectory, "commondir"))
			? ResolvePointer(Path.Combine(gitDirectory, "commondir"), "", gitDirectory)
			: gitDirectory;
		RefreshCurrentRef(gitDirectory, commonDirectory);

		var watchers = new List<FileSystemWatcher> {
			Create(gitDirectory, "HEAD", includeSubdirectories: false, _ => {
				try {
					RefreshCurrentRef(gitDirectory, commonDirectory);
				} catch (IOException error) {
					_failures.Writer.TryWrite(error);
					return;
				}
				invalidate(true);
			}),
			Create(gitDirectory, "index", includeSubdirectories: false, _ => invalidate(false)),
			// A stopped merge ends without touching HEAD or the index when it is quit, and a review waits on it.
			Create(gitDirectory, "MERGE_HEAD", includeSubdirectories: false, _ => invalidate(false)),
			// A command that only read releases the index lock with no index change.
			Create(gitDirectory, "index.lock", includeSubdirectories: false, _ => released()),
			Create(commonDirectory, "packed-refs", includeSubdirectories: false, _ => invalidate(true)),
		};

		string refs = Path.Combine(commonDirectory, "refs");
		if (Directory.Exists(refs)) {
			string remotes = Path.Combine(refs, "remotes");
			watchers.Add(Create(refs, "*", includeSubdirectories: true, change => {
				// A ref written as its folder is made is never reported itself, so the new folder stands for it.
				string path = change.FullPath;
				if (Volatile.Read(ref _currentRef) is { } current
					&& (PathIdentity.Equals(path, current)
						|| (change.ChangeType == WatcherChangeTypes.Created && PathBoundary.Contains(path, current)))) {
					invalidate(true);
				} else if (PathBoundary.Contains(remotes, path) && !path.EndsWith(".lock", StringComparison.Ordinal)) {
					remotesMoved();
				}
			}));
		}

		return watchers;
	}

	private FileSystemWatcher Create(
		string directory,
		string filter,
		bool includeSubdirectories,
		Action<FileSystemEventArgs> invalidate) {
		var watcher = new FileSystemWatcher(directory, filter) {
			IncludeSubdirectories = includeSubdirectories,
			NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
		};
		watcher.Changed += (_, e) => invalidate(e);
		watcher.Created += (_, e) => invalidate(e);
		watcher.Deleted += (_, e) => invalidate(e);
		watcher.Renamed += (_, e) => invalidate(e);
		watcher.Error += (_, e) => _failures.Writer.TryWrite(e.GetException());
		watcher.EnableRaisingEvents = true;
		return watcher;
	}

	private void RefreshCurrentRef(string gitDirectory, string commonDirectory) {
		string head = File.ReadAllText(Path.Combine(gitDirectory, "HEAD")).Trim();
		const string prefix = "ref:";
		Volatile.Write(
			ref _currentRef,
			head.StartsWith(prefix, StringComparison.Ordinal)
				? PathIdentity.Normalize(head[prefix.Length..].Trim(), commonDirectory)
				: null);
	}

	private static string ResolvePointer(string path, string prefix, string relativeTo) {
		string value = File.ReadAllText(path).Trim();
		if (!value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) {
			throw new IOException($"Invalid Git metadata pointer: {path}");
		}

		return Path.GetFullPath(value[prefix.Length..].Trim(), relativeTo);
	}
}
