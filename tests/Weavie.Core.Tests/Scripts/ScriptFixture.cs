using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Weavie.Core.Agents;
using Weavie.Core.Configuration;
using Weavie.Core.FileSystem;
using Weavie.Core.Mcp;
using Weavie.Core.Processes;
using Weavie.Core.Scripts;
using Xunit;

namespace Weavie.Core.Tests.Scripts;

/// <summary>
/// A session's armed scripts over a real loopback registry, a manual clock, and a fake process or the real shell.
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

	public ScriptEnvironment Environment(IScriptProcess process, TimeProvider time) => new() {
		Store = new ArmedScriptStore(new LocalFileSystem(), StorePath),
		Registry = Registry,
		Process = process,
		Time = time,
		WorkingDirectory = _dir.Path,
		Settings = Settings,
		Blocks = NoStructuredAgentBlocks.Instance,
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

		public IReadOnlyList<ArmedScript> Snapshot() => Target.Snapshot();
	}
}

/// <summary>Runs that end when a test says so, or are killed when cancelled.</summary>
internal sealed class FakeScriptProcess : IScriptProcess {
	private readonly Channel<FakeScriptRun> _runs = Channel.CreateUnbounded<FakeScriptRun>();

	// While set, a cancelled run only records the kill; the test ends it, as a child slow to die.
	public bool HoldKills { get; set; }

	// Thrown by the next run in place of starting it, as a fault of Weavie's own.
	public Exception? Fault { get; set; }

	public async Task<ProcessExit> RunAsync(ScriptLaunch launch, IProcessOutputSink output, CancellationToken ct) {
		if (Fault is { } fault) {
			Fault = null;
			throw fault;
		}
		var run = new FakeScriptRun(launch, output);
		using var killed = ct.Register(() => {
			run.Killed.TrySetResult();
			if (!HoldKills) run.Exit.TrySetCanceled(ct);
		});
		_runs.Writer.TryWrite(run);
		return await run.Exit.Task;
	}

	public Task<FakeScriptRun> NextAsync() => _runs.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));

	public bool Idle => _runs.Reader.Count == 0;
}

internal sealed class FakeScriptRun(ScriptLaunch launch, IProcessOutputSink output) {
	public ScriptLaunch Launch => launch;

	public TaskCompletionSource<ProcessExit> Exit { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

	public TaskCompletionSource Killed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

	public void Print(string text) => output.Write(ProcessOutputStream.Out, Encoding.UTF8.GetBytes(text));

	public void End(int code) => Exit.SetResult(new ProcessExit(code, null));
}

internal sealed class FakeScriptHost : IScriptHost {
	public long Turn { get; set; } = 1;

	public ConcurrentQueue<ScriptWake> Wakes { get; } = new();

	public ConcurrentQueue<string> Notices { get; } = new();

	// While set, a turn read signals TurnRead and waits for this, so a test can cut history between an arm's read and commit.
	public SemaphoreSlim? HeldTurnRead { get; set; }

	public SemaphoreSlim TurnRead { get; } = new(0);

	public long CurrentTurnId() {
		TurnRead.Release();
		HeldTurnRead?.Wait(TimeSpan.FromSeconds(10));
		return Turn;
	}

	public void QueueWake(ScriptWake wake) => Wakes.Enqueue(wake);

	public void Notify(string text) => Notices.Enqueue(text);
}
