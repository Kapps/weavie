using System.Text.Json;
using System.Text.Json.Serialization;
using Weavie.Core.FileSystem;

namespace Weavie.Core.Workspaces;

/// <summary>
/// The app-global most-recently-opened workspace list (most-recent first, one entry per workspace), persisted atomically
/// to <c>~/.weavie/recents.json</c>. A malformed file is backed up to <c>recents.json.bad</c> and reset rather than
/// throwing.
/// </summary>
public sealed partial class RecentWorkspaces : JsonDocumentStore {
	private List<Workspace> _items = [];

	/// <summary>Creates the store over <paramref name="path"/> (default <c>~/.weavie/recents.json</c>), loading it now.</summary>
	/// <param name="fileSystem">The filesystem the list persists through.</param>
	/// <param name="path">The backing file, or <c>null</c> for the default.</param>
	public RecentWorkspaces(IFileSystem fileSystem, string? path)
		: base(fileSystem, path ?? WeaviePaths.RecentsFile) {
		Load();
	}

	/// <summary>Raised (off the UI thread) after the list changes, so menus can refresh.</summary>
	public event Action? Changed;

	/// <summary>The recent workspaces, most-recent first. Snapshot copy; safe to enumerate.</summary>
	public IReadOnlyList<Workspace> Items {
		get { lock (Gate) { return [.. _items]; } }
	}

	/// <summary>The most-recently-opened workspace, or <c>null</c> when there is no history.</summary>
	public Workspace? LastOpened {
		get { lock (Gate) { return _items.Count > 0 ? _items[0] : null; } }
	}

	/// <summary>Records <paramref name="workspace"/> as the most-recently-opened one (moved to front, deduped).</summary>
	public void Add(Workspace workspace) {
		ArgumentNullException.ThrowIfNull(workspace);
		lock (Gate) {
			_items.RemoveAll(item => item.Id == workspace.Id);
			_items.Insert(0, workspace);
			PersistLocked();
		}

		Changed?.Invoke();
	}

	/// <summary>Drops <paramref name="workspace"/> from the list (e.g. a folder that no longer exists).</summary>
	public void Remove(Workspace workspace) {
		ArgumentNullException.ThrowIfNull(workspace);
		bool removed;
		lock (Gate) {
			removed = _items.RemoveAll(item => item.Id == workspace.Id) > 0;
			if (removed) {
				PersistLocked();
			}
		}

		if (removed) {
			Changed?.Invoke();
		}
	}

	/// <inheritdoc/>
	protected override void Restore(string? text) {
		var document = text is null ? null : JsonSerializer.Deserialize(text, RecentWorkspacesJson.Default.RecentsDocument);
		try {
			_items = document?.Recents is { } recents ? [.. recents.Where(key => !string.IsNullOrWhiteSpace(key)).Select(Workspace.Parse)] : [];
		} catch (FormatException ex) {
			throw new JsonException(ex.Message, ex);
		}
	}

	/// <inheritdoc/>
	protected override string Render() =>
		JsonSerializer.Serialize(new RecentsDocument { Version = 1, Recents = [.. _items.Select(item => item.Key)] }, RecentWorkspacesJson.Default.RecentsDocument);

	private sealed class RecentsDocument {
		[JsonPropertyName("version")]
		public int Version { get; set; }

		[JsonPropertyName("recents")]
		public List<string> Recents { get; set; } = [];
	}

	[JsonSourceGenerationOptions(WriteIndented = true)]
	[JsonSerializable(typeof(RecentsDocument))]
	private sealed partial class RecentWorkspacesJson : JsonSerializerContext;
}
