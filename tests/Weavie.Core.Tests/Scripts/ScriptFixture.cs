using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Weavie.Core.Agents;
using Weavie.Core.Configuration;
using Weavie.Core.FileSystem;
using Weavie.Core.Mcp;
using Weavie.Core.Scripts;
using Weavie.Scripts;
using Weavie.Scripts.Tests;
using Xunit;

namespace Weavie.Core.Tests.Scripts;

/// <summary>
/// A session's armed scripts over a real loopback registry and store, a manual clock, and a fake process or the real shell.
/// <see cref="OpenAsync()"/> builds them through <see cref="Environment"/>, the one place a <see cref="ScriptEnvironment"/> is made.
/// </summary>
internal sealed class ScriptFixture : IAsyncDisposable {
	public const string Token = "abcdef0123456789abcdef0123456789";

	private readonly TempDirectory _dir = new("weavie-script-tests");
	private readonly ScriptsSlot _slot = new();

	public ScriptFixture() {
		Settings = CoreSettings.CreateStore(_dir.Combine("settings.toml"), enableWatcher: false);
		Registry = TestMcp.Registry(Token, FakeDiffPresenter.AlwaysKeep(), [_dir.Path], Settings, _slot);
	}

	public ManualTimeProvider Time { get; } = new();

	public FakeScriptProcess Process { get; } = new();

	public FakeScriptHost Host { get; } = new();

	public SettingsStore Settings { get; }

	public CapabilityRegistryHost Registry { get; }

	private ArmedScripts? _scripts;

	public ArmedScripts Scripts => _scripts ?? throw new InvalidOperationException("Open the scripts first.");

	public string StorePath => _dir.Combine("armed-scripts.json");

	public string WorkspaceDirectory => _dir.Combine("workspace");

	/// <summary>The library the scripts arm entries from: a personal folder beside the worktree, and the worktree's own.</summary>
	public ScriptLibrary Library => new(DiskScriptLibraryFiles.Instance, _dir.Combine("personal-scripts"), WeaviePaths.RepositoryScriptsDir(_dir.Path));

	public ScriptEnvironment Environment(IScriptProcess process, TimeProvider time) => new() {
		Sources = new ScriptSourceArchive(new LocalFileSystem(), _dir.Path, _dir.Combine("workspace", "script-sources")),
		Store = new ArmedScriptStore(new LocalFileSystem(), StorePath),
		Credentials = new RegistryScriptCredentials(Registry, NoStructuredAgentBlocks.Instance),
		Process = process,
		Time = time,
		Library = Library,
		CopiesFolder = _dir.Combine("workspace", "script-copies"),
		WorkingDirectory = _dir.Path,
		KeptRuns = () => Settings.RequireInt(ScriptSettings.KeptRuns),
	};

	// Pauses the current set, if any, and loads and resumes a fresh one from the saved file.
	public async Task<ArmedScripts> OpenAsync(IScriptProcess process, TimeProvider time) {
		if (_scripts is not null) await _scripts.DisposeAsync();
		_scripts = new ArmedScripts(Environment(process, time), Host);
		_slot.Target = _scripts;
		_scripts.Resume();
		return _scripts;
	}

	public Task<ArmedScripts> OpenAsync() => OpenAsync(Process, Time);

	public ArmedScript Script(string name) => Assert.Single(Scripts.Snapshot(), script => script.Name == name);

	public Task<ArmedScript> ArmAsync(string name, long? interval, long limit) =>
		Scripts.ArmAsync(new ScriptArming(name, $"{name} for a test", "echo hi", interval, limit), CancellationToken.None);

	// One tools/call over the registry's Streamable HTTP endpoint with <paramref name="token"/>.
	public async Task<JsonDocument> CallAsync(string token, string tool, string arguments) {
		using var client = new HttpClient();
		using var request = new HttpRequestMessage(HttpMethod.Post, Registry.StreamableHttpUrl) {
			Content = new StringContent($$$"""{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"{{{tool}}}","arguments":{{{arguments}}}}}""", Encoding.UTF8, "application/json"),
		};
		request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
		using var response = await client.SendAsync(request);
		return await TestMcp.ReadResponseAsync(response);
	}

	public static string Text(JsonDocument response) =>
		response.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!;

	public static bool IsError(JsonDocument response) =>
		response.RootElement.GetProperty("result").TryGetProperty("isError", out var error) && error.GetBoolean();

	public async ValueTask DisposeAsync() {
		if (_scripts is not null) await _scripts.DisposeAsync();
		await Registry.DisposeAsync();
		Settings.Dispose();
		_dir.Dispose();
	}

	// The registry is built before the scripts it offers, as a session builds them.
	private sealed class ScriptsSlot : IScriptRegistry {
		public IScriptRegistry Target { get; set; } = ScriptRegistry.None;

		public Task<ArmedScript> ArmAsync(ScriptArming arming, CancellationToken ct) => Target.ArmAsync(arming, ct);

		public Task<ArmedScript> ArmFromLibraryAsync(LibraryScriptArming arming, CancellationToken ct) => Target.ArmFromLibraryAsync(arming, ct);

		public IReadOnlyList<ArmedScript> Snapshot() => Target.Snapshot();

		public ScriptLibrary Library => Target.Library;
	}
}
