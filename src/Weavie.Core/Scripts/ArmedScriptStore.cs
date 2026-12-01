using System.Globalization;
using Weavie.Core.FileSystem;
using Weavie.Scripts;

namespace Weavie.Core.Scripts;

/// <summary>
/// A session worktree's armed scripts, persisted atomically to <c>~/.weavie/workspaces/&lt;id&gt;/armed-scripts.json</c>. Each
/// ended run's output is written once to its own file under <see cref="RunsDirectory"/>, so a save rewrites only metadata.
/// An unreadable file is set aside to <c>.bad</c> and reported through <see cref="LoadFailure"/>.
/// </summary>
public sealed class ArmedScriptStore : JsonDocumentStore, IArmedScriptStore {
	private readonly IFileSystem _fileSystem;
	private readonly string _runs;
	// The ended runs whose output is on disk.
	private readonly HashSet<string> _saved = new(StringComparer.Ordinal);
	private ArmedScriptsDocument _document = ArmedScriptsDocument.Empty;

	/// <summary>Creates the store over <paramref name="path"/>, loading it now.</summary>
	public ArmedScriptStore(IFileSystem fileSystem, string path) : base(fileSystem, path) {
		_fileSystem = fileSystem;
		_runs = RunsDirectory(path);
		Load();
	}

	/// <summary>Where the store saved at <paramref name="path"/> keeps its runs' output.</summary>
	public static string RunsDirectory(string path) => Path.ChangeExtension(path, ".runs");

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
			PersistLocked(SaveOutputsLocked);
		}
	}

	/// <inheritdoc/>
	protected override void OnPersistFailed(Exception cause) =>
		throw new ScriptException($"Could not save armed scripts in {FilePath}: {cause.Message}");

	/// <inheritdoc/>
	protected override void Restore(string? text) {
		_saved.Clear();
		var document = text is null ? ArmedScriptsDocument.Empty : ArmedScriptsDocument.Read(text);
		_document = document with {
			Scripts = [.. document.Scripts.Select(script => script with {
				Runs = [.. script.Runs.Select(run => {
					if (run.Outcome is null) return run;
					string key = Key(script, run);
					_saved.Add(key);
					string path = OutputPath(key);
					return _fileSystem.FileExists(path) ? run with { Output = _fileSystem.ReadAllText(path) } : run;
				})],
			})],
		};
	}

	/// <inheritdoc/>
	protected override string Render() => _document.Write();

	/// <inheritdoc/>
	protected override void OnUnusable(string? text, Exception cause) {
		base.OnUnusable(text, cause);
		LoadFailure = $"The saved armed scripts in {FilePath} couldn't be read ({cause.Message}); they were set aside.";
	}

	// Writes each newly ended run's output and deletes the output of runs the document no longer keeps.
	private void SaveOutputsLocked() {
		HashSet<string> kept = new(StringComparer.Ordinal);
		foreach (var script in _document.Scripts) {
			foreach (var run in script.Runs.Where(run => run.Outcome is not null)) {
				string key = Key(script, run);
				kept.Add(key);
				if (_saved.Contains(key)) continue;
				if (run.Output.Length > 0) _fileSystem.WriteAllTextAtomic(OutputPath(key), run.Output);
				_saved.Add(key);
			}
		}
		foreach (string key in _saved.Except(kept).ToList()) {
			_fileSystem.DeleteFile(OutputPath(key));
			_saved.Remove(key);
		}
	}

	private string OutputPath(string key) => Path.Combine(_runs, key + ".log");

	private static string Key(ArmedScript script, ScriptRun run) =>
		string.Create(CultureInfo.InvariantCulture, $"{script.Id}-{run.Started.ToUnixTimeMilliseconds()}");
}
