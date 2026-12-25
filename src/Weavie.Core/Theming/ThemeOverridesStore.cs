using System.Text.Json;
using System.Text.Json.Serialization;
using Weavie.Core.FileSystem;

namespace Weavie.Core.Theming;

/// <summary>
/// Per-theme color overrides, persisted to <c>~/.weavie/theme-overrides.json</c> keyed by theme id, so overrides
/// stay with their theme across switches; each theme's ops are an ordered list applied at resolve time (undo =
/// pop the last). Writes are atomic; a malformed file is backed up to <c>theme-overrides.json.bad</c> and reset.
/// </summary>
public sealed partial class ThemeOverridesStore : JsonDocumentStore {
	private Dictionary<string, List<ThemeOverrideOp>> _overrides = [];

	/// <summary>Creates the store over <paramref name="path"/> (default <c>~/.weavie/theme-overrides.json</c>) and loads it.</summary>
	/// <param name="fileSystem">The filesystem the overrides persist through.</param>
	/// <param name="path">The backing file, or <c>null</c> for the default.</param>
	public ThemeOverridesStore(IFileSystem fileSystem, string? path)
		: base(fileSystem, path ?? WeaviePaths.ThemeOverridesFile) {
		Load();
	}

	/// <summary>Raised (off the UI thread) after a theme's overrides change, carrying that theme's id.</summary>
	public event Action<string>? Changed;

	/// <summary>The override ops for <paramref name="themeId"/>, in order (empty if none). Snapshot copy.</summary>
	public IReadOnlyList<ThemeOverrideOp> Get(string themeId) {
		ArgumentException.ThrowIfNullOrEmpty(themeId);
		using (Shared()) {
			return _overrides.TryGetValue(themeId, out var ops) ? [.. ops] : [];
		}
	}

	/// <summary>Appends <paramref name="op"/> to <paramref name="themeId"/>'s ordered op list.</summary>
	public void Append(string themeId, ThemeOverrideOp op) {
		ArgumentException.ThrowIfNullOrEmpty(themeId);
		ArgumentNullException.ThrowIfNull(op);
		using (SharedChange()) {
			if (!_overrides.TryGetValue(themeId, out var ops)) {
				ops = [];
				_overrides[themeId] = ops;
			}

			ops.Add(op);
			PersistLocked();
		}

		Changed?.Invoke(themeId);
	}

	/// <summary>Removes <paramref name="themeId"/>'s <c>set</c> ops for <paramref name="key"/>; returns false if it had none.</summary>
	public bool RemoveSets(string themeId, string key) {
		ArgumentException.ThrowIfNullOrEmpty(themeId);
		ArgumentException.ThrowIfNullOrEmpty(key);
		using (SharedChange()) {
			if (!_overrides.TryGetValue(themeId, out var ops) || ops.RemoveAll(op => op is ThemeOverrideSet set && set.Key == key) == 0) {
				return false;
			}

			if (ops.Count == 0) {
				_overrides.Remove(themeId);
			}

			PersistLocked();
		}

		Changed?.Invoke(themeId);
		return true;
	}

	/// <summary>Removes the last op for <paramref name="themeId"/> (the spec's undo); returns false if there were none.</summary>
	public bool UndoLast(string themeId) {
		ArgumentException.ThrowIfNullOrEmpty(themeId);
		bool removed;
		using (SharedChange()) {
			if (_overrides.TryGetValue(themeId, out var ops) && ops.Count > 0) {
				ops.RemoveAt(ops.Count - 1);
				if (ops.Count == 0) {
					_overrides.Remove(themeId);
				}

				removed = true;
				PersistLocked();
			} else {
				removed = false;
			}
		}

		if (removed) {
			Changed?.Invoke(themeId);
		}

		return removed;
	}

	/// <summary>Clears all overrides for <paramref name="themeId"/> (the spec's reset); returns false if there were none.</summary>
	public bool Clear(string themeId) {
		ArgumentException.ThrowIfNullOrEmpty(themeId);
		bool removed;
		using (SharedChange()) {
			removed = _overrides.Remove(themeId);
			if (removed) {
				PersistLocked();
			}
		}

		if (removed) {
			Changed?.Invoke(themeId);
		}

		return removed;
	}

	/// <inheritdoc/>
	protected override void Restore(string? text) {
		var document = text is null ? null : JsonSerializer.Deserialize(text, ThemeOverridesStoreJson.Default.OverridesDocument);
		_overrides = [];
		foreach (var (themeId, ops) in document?.Overrides ?? []) {
			if (!string.IsNullOrWhiteSpace(themeId) && ops is { Count: > 0 }) {
				_overrides[themeId] = [.. ops];
			}
		}
	}

	/// <inheritdoc/>
	protected override string Render() => JsonSerializer.Serialize(
		new OverridesDocument { Version = 1, Overrides = _overrides.ToDictionary(kv => kv.Key, kv => kv.Value) }, ThemeOverridesStoreJson.Default.OverridesDocument);

	private sealed class OverridesDocument {
		[JsonPropertyName("version")]
		public int Version { get; set; }

		[JsonPropertyName("overrides")]
		public Dictionary<string, List<ThemeOverrideOp>> Overrides { get; set; } = [];
	}

	[JsonSourceGenerationOptions(WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
	[JsonSerializable(typeof(OverridesDocument))]
	private sealed partial class ThemeOverridesStoreJson : JsonSerializerContext;
}
