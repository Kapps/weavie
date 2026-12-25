using System.Text.Json;
using System.Text.Json.Serialization;
using Weavie.Core.FileSystem;

namespace Weavie.Core.Sessions;

/// <summary>
/// The window chrome's app-global UI state (<see cref="PanelPinned"/>, <see cref="PanelWidth"/>,
/// <see cref="ParkedCollapsed"/>, <see cref="FullscreenWidth"/>, and <see cref="PeekWidth"/>), persisted atomically to
/// <c>~/.weavie/rail-state.json</c>. Its own file, never settings.toml — it's runtime UI state the host owns on the
/// web's behalf, so it stays off the Claude-facing settings surface. What each workspace was left on is its own
/// <see cref="WorkspaceRailStore"/>. A malformed file is backed up to <c>rail-state.json.bad</c> and reset.
/// </summary>
public sealed partial class RailStateStore : ObservedDocumentStore {
	/// <summary>The pinned session panel's width before the user resizes it.</summary>
	public const int DefaultPanelWidth = 300;

	/// <summary>The fullscreen pane's centered column width before the user drags it.</summary>
	public const int DefaultFullscreenWidth = 1200;

	/// <summary>The <see cref="FullscreenWidth"/> meaning the column fills the pane area at any window size.</summary>
	public const int FillFullscreenWidth = 0;

	/// <summary>The <see cref="PeekWidth"/> meaning Quick Peek opens at its font-relative default width.</summary>
	public const int DefaultPeekWidth = 0;

	private bool _panelPinned = true;
	private int _panelWidth = DefaultPanelWidth;
	private int _fullscreenWidth = DefaultFullscreenWidth;
	private bool _parkedCollapsed = true;
	private int _peekWidth = DefaultPeekWidth;

	/// <summary>Creates the store over <paramref name="path"/> (default <c>~/.weavie/rail-state.json</c>), loading it now.</summary>
	/// <param name="fileSystem">The filesystem the state persists through.</param>
	/// <param name="path">The backing file, or <c>null</c> for the default.</param>
	public RailStateStore(IFileSystem fileSystem, string? path)
		: base(fileSystem, path ?? WeaviePaths.RailStateFile) {
		Load();
	}

	/// <summary>Whether unloaded ("parked") sessions are folded away in the rail and session panel.</summary>
	public bool ParkedCollapsed {
		get { using (Shared()) { return _parkedCollapsed; } }
	}

	/// <summary>Folds or unfolds parked sessions. No-op (no write, no event) when unchanged.</summary>
	public void SetParkedCollapsed(bool collapsed) => Update(ref _parkedCollapsed, collapsed);

	/// <summary>Whether the session panel is docked open beside the rail.</summary>
	public bool PanelPinned {
		get { using (Shared()) { return _panelPinned; } }
	}

	/// <summary>Docks or undocks the session panel. No-op (no write, no event) when unchanged.</summary>
	public void SetPanelPinned(bool pinned) => Update(ref _panelPinned, pinned);

	/// <summary>The pinned session panel's width in CSS pixels.</summary>
	public int PanelWidth {
		get { using (Shared()) { return _panelWidth; } }
	}

	/// <summary>Records the pinned panel's resized width. No-op (no write, no event) when unchanged.</summary>
	public void SetPanelWidth(int width) => Update(ref _panelWidth, width);

	/// <summary>The fullscreen pane's centered column width in CSS pixels, or <see cref="FillFullscreenWidth"/>.</summary>
	public int FullscreenWidth {
		get { using (Shared()) { return _fullscreenWidth; } }
	}

	/// <summary>Records the fullscreen column's dragged width. No-op (no write, no event) when unchanged.</summary>
	public void SetFullscreenWidth(int width) => Update(ref _fullscreenWidth, width);

	/// <summary>Quick Peek's dragged width in CSS pixels, or <see cref="DefaultPeekWidth"/>.</summary>
	public int PeekWidth {
		get { using (Shared()) { return _peekWidth; } }
	}

	/// <summary>Records Quick Peek's dragged width. No-op (no write, no event) when unchanged.</summary>
	public void SetPeekWidth(int width) => Update(ref _peekWidth, width);

	/// <inheritdoc/>
	protected override void Restore(string? text) {
		var document = (text is null ? null : JsonSerializer.Deserialize(text, RailStateStoreJson.Default.Document)) ?? new Document();
		_panelPinned = document.PanelPinned;
		_panelWidth = document.PanelWidth;
		_parkedCollapsed = document.ParkedCollapsed;
		_fullscreenWidth = document.FullscreenWidth;
		_peekWidth = document.PeekWidth;
	}

	/// <inheritdoc/>
	protected override string Render() => JsonSerializer.Serialize(
		new Document {
			Version = 3,
			PanelPinned = _panelPinned,
			PanelWidth = _panelWidth,
			ParkedCollapsed = _parkedCollapsed,
			FullscreenWidth = _fullscreenWidth,
			PeekWidth = _peekWidth,
		},
		RailStateStoreJson.Default.Document);

	private sealed class Document {
		[JsonPropertyName("version")]
		public int Version { get; set; }

		[JsonPropertyName("panelPinned")]
		public bool PanelPinned { get; set; } = true;

		[JsonPropertyName("panelWidth")]
		public int PanelWidth { get; set; } = DefaultPanelWidth;

		[JsonPropertyName("parkedCollapsed")]
		public bool ParkedCollapsed { get; set; } = true;

		[JsonPropertyName("fullscreenWidth")]
		public int FullscreenWidth { get; set; } = DefaultFullscreenWidth;

		[JsonPropertyName("peekWidth")]
		public int PeekWidth { get; set; } = DefaultPeekWidth;
	}

	[JsonSourceGenerationOptions(WriteIndented = true)]
	[JsonSerializable(typeof(Document))]
	private sealed partial class RailStateStoreJson : JsonSerializerContext;
}
