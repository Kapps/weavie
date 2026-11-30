using Weavie.Core.FileSystem;
using Weavie.Scripts;

namespace Weavie.Core.Scripts;

/// <summary>
/// A session worktree's armed scripts, persisted atomically to <c>~/.weavie/workspaces/&lt;id&gt;/armed-scripts.json</c>. An
/// unreadable file is set aside to <c>.bad</c> and reported through <see cref="LoadFailure"/>.
/// </summary>
public sealed class ArmedScriptStore : JsonDocumentStore, IArmedScriptStore {
	private ArmedScriptsDocument _document = ArmedScriptsDocument.Empty;

	/// <summary>Creates the store over <paramref name="path"/>, loading it now.</summary>
	public ArmedScriptStore(IFileSystem fileSystem, string path) : base(fileSystem, path) {
		Load();
	}

	/// <inheritdoc/>
	public string? LoadFailure { get; private set; }

	/// <inheritdoc/>
	public ArmedScriptsDocument Document {
		get { lock (Gate) return _document; }
	}

	/// <inheritdoc/>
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
	protected override void Restore(string? text) => _document = text is null ? ArmedScriptsDocument.Empty : ArmedScriptsDocument.Read(text);

	/// <inheritdoc/>
	protected override string Render() => _document.Write();

	/// <inheritdoc/>
	protected override void OnUnusable(string? text, Exception cause) {
		base.OnUnusable(text, cause);
		LoadFailure = $"The saved armed scripts in {FilePath} couldn't be read ({cause.Message}); they were set aside.";
	}
}
