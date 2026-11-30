using System.Text.Json;
using System.Text.Json.Serialization;
using Weavie.Core.FileSystem;

namespace Weavie.Core.Scripts;

/// <summary>A session's armed scripts and the wakes not yet delivered to its agent.</summary>
/// <param name="Scripts">Every script, live or ended, in arming order.</param>
/// <param name="PendingWakes">Wakes queued and not yet sent.</param>
public sealed record ArmedScriptsDocument(IReadOnlyList<ArmedScript> Scripts, IReadOnlyList<ScriptWake> PendingWakes) {
	/// <summary>No scripts and no wakes.</summary>
	public static ArmedScriptsDocument Empty { get; } = new([], []);
}

/// <summary>
/// A session worktree's armed scripts, persisted atomically to <c>~/.weavie/workspaces/&lt;id&gt;/armed-scripts.json</c>. An
/// unreadable file is set aside to <c>.bad</c> and reported through <see cref="LoadFailure"/>.
/// </summary>
public sealed partial class ArmedScriptStore : JsonDocumentStore {
	private ArmedScriptsDocument _document = ArmedScriptsDocument.Empty;

	/// <summary>Creates the store over <paramref name="path"/>, loading it now.</summary>
	public ArmedScriptStore(IFileSystem fileSystem, string path) : base(fileSystem, path) {
		Load();
	}

	/// <summary>Why the saved file could not be read, when it couldn't.</summary>
	public string? LoadFailure { get; private set; }

	/// <summary>The saved document.</summary>
	public ArmedScriptsDocument Document {
		get { lock (Gate) return _document; }
	}

	/// <summary>Saves <paramref name="document"/>; throws <see cref="ScriptException"/> when the file can't be written.</summary>
	public void Save(ArmedScriptsDocument document) {
		ArgumentNullException.ThrowIfNull(document);
		lock (Gate) {
			_document = document;
			PersistLocked();
		}
	}

	/// <inheritdoc/>
	protected override void OnPersistFailed(Exception cause) =>
		throw new ScriptException($"Could not save armed scripts in {FilePath}: {cause.Message}");

	/// <inheritdoc/>
	protected override void Restore(string? text) => _document = text is null
		? ArmedScriptsDocument.Empty
		: JsonSerializer.Deserialize(text, ArmedScriptJson.Default.ArmedScriptsDocument) ?? throw new JsonException("The armed scripts document is empty.");

	/// <inheritdoc/>
	protected override string Render() => JsonSerializer.Serialize(_document, ArmedScriptJson.Default.ArmedScriptsDocument);

	/// <inheritdoc/>
	protected override void OnUnusable(string? text, Exception cause) {
		base.OnUnusable(text, cause);
		LoadFailure = $"The saved armed scripts in {FilePath} couldn't be read ({cause.Message}); they were set aside.";
	}

	[JsonSourceGenerationOptions(
		WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true,
		RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true)]
	[JsonSerializable(typeof(ArmedScriptsDocument))]
	private sealed partial class ArmedScriptJson : JsonSerializerContext;
}
