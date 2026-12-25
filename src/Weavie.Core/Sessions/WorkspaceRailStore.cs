using System.Text.Json;
using System.Text.Json.Serialization;
using Weavie.Core.FileSystem;

namespace Weavie.Core.Sessions;

/// <summary>
/// Where one workspace was left: its <see cref="Selected"/> session and the <see cref="LastLocation"/> it created a
/// session on. Persisted to <c>~/.weavie/workspaces/&lt;id&gt;/rail-state.json</c>, so a workspace never opens on
/// another's session or machine. Runtime UI state, never settings.toml.
/// </summary>
public sealed partial class WorkspaceRailStore : ObservedDocumentStore {
	private const string DefaultLocation = "local";

	private string _lastLocation = DefaultLocation;
	private (string BackendId, string Slot)? _selected;

	/// <summary>Creates the store over <paramref name="path"/>, loading it now.</summary>
	public WorkspaceRailStore(IFileSystem fileSystem, string path) : base(fileSystem, path) {
		Load();
	}

	/// <summary>The backend id the workspace's last session was created on (<c>local</c> by default).</summary>
	public string LastLocation {
		get { lock (Gate) { return _lastLocation; } }
	}

	/// <summary>The last client-selected backend and stable session slot, or <c>null</c> before any selection.</summary>
	public (string BackendId, string Slot)? Selected {
		get { lock (Gate) { return _selected; } }
	}

	/// <summary>Records the backend a session was just created on. No-op (no write, no event) when unchanged.</summary>
	public void SetLastLocation(string location) => Update(ref _lastLocation, string.IsNullOrWhiteSpace(location) ? DefaultLocation : location);

	/// <summary>Records the client-selected backend and stable session slot. No-op when unchanged or blank.</summary>
	public void SetSelected(string backendId, string slot) {
		if (string.IsNullOrWhiteSpace(backendId) || string.IsNullOrWhiteSpace(slot)) {
			return;
		}

		Update<(string BackendId, string Slot)?>(ref _selected, (backendId, slot));
	}

	/// <inheritdoc/>
	protected override void Restore(string? text) {
		var document = (text is null ? null : JsonSerializer.Deserialize(text, WorkspaceRailStoreJson.Default.Document)) ?? new Document();
		_lastLocation = string.IsNullOrWhiteSpace(document.LastLocation) ? DefaultLocation : document.LastLocation;
		_selected = document.Selected is { BackendId.Length: > 0, Slot.Length: > 0 } selected
			? (selected.BackendId, selected.Slot)
			: null;
	}

	/// <inheritdoc/>
	protected override string Render() => JsonSerializer.Serialize(
		new Document {
			LastLocation = _lastLocation,
			Selected = _selected is { } selected
				? new SelectionEntry { BackendId = selected.BackendId, Slot = selected.Slot }
				: null,
		},
		WorkspaceRailStoreJson.Default.Document);

	private sealed class Document {
		[JsonPropertyName("lastLocation")]
		public string LastLocation { get; set; } = DefaultLocation;

		[JsonPropertyName("selected")]
		public SelectionEntry? Selected { get; set; }
	}

	private sealed class SelectionEntry {
		[JsonPropertyName("backendId")]
		public string BackendId { get; set; } = string.Empty;

		[JsonPropertyName("slot")]
		public string Slot { get; set; } = string.Empty;
	}

	[JsonSourceGenerationOptions(WriteIndented = true)]
	[JsonSerializable(typeof(Document))]
	private sealed partial class WorkspaceRailStoreJson : JsonSerializerContext;
}
