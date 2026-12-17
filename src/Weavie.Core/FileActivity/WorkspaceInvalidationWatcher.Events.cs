using Weavie.Core.FileSystem;
using Weavie.Core.Workspaces;

namespace Weavie.Core.FileActivity;

public sealed partial class WorkspaceInvalidationWatcher {
	private void OnCreated(FileSystemEventArgs e) {
		RecordCreated(e.FullPath);
		SignalRefresh(e.FullPath);
	}

	private void RecordCreated(string path) {
		if (RecordKnown(path, FileInvalidationKind.Created)) return;
		string directory = WorkspacePaths.CanonicalFsPath(Path.GetFullPath(path));
		if (_inventory.LastSnapshot is not { } snapshot || !snapshot.Directories.Contains(directory)) return;

		// Git still lists tracked descendants while the directory is gone. Arm its replacement before
		// reporting files already restored, so writes during regeneration are covered on both sides.
		foreach (string child in WorkspaceInventory.AtOrBeneath(snapshot.Directories, directory))
			_directoryWatchers.EnsureWatching(child);
		foreach (string file in WorkspaceInventory.Beneath(snapshot.Files, directory))
			if (File.Exists(file)) Record(file, FileInvalidationKind.Created);
	}

	// A content write can't add or remove an inventoried path, so only an ignore-rule edit re-lists anything.
	private void OnChanged(FileSystemEventArgs e) {
		RecordKnown(e.FullPath, FileInvalidationKind.Changed);
		if (WorkspacePaths.IsIgnoreRuleFile(e.FullPath)) {
			SignalRefresh(e.FullPath);
		}
	}

	private void OnDeleted(FileSystemEventArgs e) {
		var descendants = KnownDescendants(e.FullPath);
		if (descendants.Count > 0) {
			foreach (string file in descendants) {
				Record(file, FileInvalidationKind.Deleted);
			}
		} else {
			RecordKnown(e.FullPath, FileInvalidationKind.Deleted);
		}

		SignalRefresh(e.FullPath);
	}

	private void OnRenamed(string oldPath, string newPath) {
		var descendants = KnownDescendants(oldPath);
		if (descendants.Count > 0) {
			foreach (string oldFile in descendants) {
				string newFile = Path.Combine(newPath, Path.GetRelativePath(oldPath, oldFile));
				Record(oldFile, FileInvalidationKind.Deleted);
				Record(newFile, FileInvalidationKind.Created);
			}
		} else {
			RecordKnown(oldPath, FileInvalidationKind.Deleted);
		}

		RecordCreated(newPath);
		SignalRefresh(oldPath);
		SignalRefresh(newPath);
	}

	private void OnError(Exception error) {
		Interlocked.CompareExchange(ref _watcherFailure, error, null);
		SignalFullRefresh();
	}

	private bool RecordKnown(string fullPath, FileInvalidationKind kind) {
		if (_inventory.Lists(fullPath)) {
			Record(fullPath, kind);
			return true;
		}

		return false;
	}

	private IReadOnlyList<string> KnownDescendants(string directory) => _inventory.LastSnapshot is { } snapshot
		? [.. WorkspaceInventory.Beneath(snapshot.Files, WorkspacePaths.CanonicalFsPath(Path.GetFullPath(directory)))]
		: [];

	internal void Record(string fullPath, FileInvalidationKind kind) {
		string canonical = WorkspacePaths.CanonicalFsPath(Path.GetFullPath(fullPath));
		lock (_flushLock) {
			if (_disposed) {
				return;
			}

			if (kind != FileInvalidationKind.Changed) {
				// Re-keyed, so the batch names the path as this event spells it.
				_pending.TryRemove(canonical, out _);
				_pending[canonical] = kind;
			} else {
				_pending.TryAdd(canonical, kind);
			}
			_debounceTimer?.Change(_debounce, Timeout.InfiniteTimeSpan);
		}
	}

	private void Flush() {
		lock (_flushLock) {
			if (_disposed) {
				return;
			}
			DeliverPendingLocked();
		}
	}
}
