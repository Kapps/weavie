using Xunit;

namespace Weavie.Scripts.Tests;

/// <summary>A session's armed scripts over an in-memory store, a manual clock, a fake process, and credentials that grant nothing.</summary>
internal sealed class ScriptFixture : IAsyncDisposable {
	private ArmedScripts? _scripts;

	public ManualTimeProvider Time { get; } = new();

	public FakeScriptProcess Process { get; } = new();

	public FakeScriptHost Host { get; } = new();

	public MemoryScriptStore Store { get; } = new();

	public long KeptRuns { get; set; } = 10;

	public FakeLibraryFiles Library { get; } = new();

	public ArmedScripts Scripts => _scripts ?? throw new InvalidOperationException("Open the scripts first.");

	// Pauses the current set, if any, and loads and resumes a fresh one from the saved document.
	public async Task OpenAsync() {
		if (_scripts is not null) await _scripts.DisposeAsync();
		_scripts = new ArmedScripts(new ScriptEnvironment {
			Sources = Store,
			Store = Store,
			Credentials = NoCredentials.Instance,
			Process = Process,
			Time = Time,
			Library = new ScriptLibrary(Library, "personal", "worktree/.weavie/scripts"),
			CopiesFolder = "copies",
			WorkingDirectory = "worktree",
			KeptRuns = () => KeptRuns,
		}, Host);
		_scripts.Resume();
	}

	public ArmedScript Script(string name) => Assert.Single(Scripts.Snapshot(), script => script.Name == name);

	public Task<ArmedScript> ArmAsync(string name, long? interval, long limit) =>
		Scripts.ArmAsync(new ScriptArming(name, $"{name} for a test", "echo hi", interval, limit), CancellationToken.None);

	public async ValueTask DisposeAsync() {
		if (_scripts is not null) await _scripts.DisposeAsync();
	}

	private sealed class NoCredentials : IScriptCredentials, IScriptCredential {
		public static NoCredentials Instance { get; } = new();

		public IReadOnlyDictionary<string, string> Environment { get; } = new Dictionary<string, string>();

		public IScriptCredential Mint(IRegistryCallLog log) => this;

		public ValueTask DisposeAsync() => ValueTask.CompletedTask;
	}
}

/// <summary>A saved document held in memory; while <see cref="FailSaves"/> is set every save fails as a full disk would.</summary>
internal sealed class MemoryScriptStore : IArmedScriptStore, IScriptSourceArchive {
	public ScriptCapture Capture(string path) => throw new InvalidOperationException($"Unexpected workspace source {path}");

	public string Read(string version) => throw new InvalidOperationException($"Unexpected source version {version}");

	public void Retain(IReadOnlySet<string> versions) => Assert.Empty(versions);

	public bool FailSaves { get; set; }

	public ArmedScriptsDocument Document { get; private set; } = ArmedScriptsDocument.Empty;

	public string? LoadFailure => null;

	public void Save(ArmedScriptsDocument document) {
		if (FailSaves) throw new ScriptException("Could not save armed scripts: the disk is full");
		Document = document;
	}
}
