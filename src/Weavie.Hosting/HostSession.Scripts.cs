using Weavie.Core;
using Weavie.Core.Agents;
using Weavie.Core.Configuration;
using Weavie.Core.FileSystem;
using Weavie.Core.Mcp;
using Weavie.Core.Scripts;
using Weavie.Core.Sessions;
using Weavie.Core.Workspaces;
using Weavie.Hosting.Messaging;
using Weavie.Scripts;

namespace Weavie.Hosting;

// The session's armed scripts: they run with no model, publish on the 'scripts' feature, and wake the agent with one
// turn when it is free. They never make the session Waiting. See docs/specs/token-free-waiting/design.md.
public sealed partial class HostSession {
	private readonly IdleTurnDelivery<ScriptWakesDue> _scriptWakes;
	private readonly Lock _scriptListGate = new();
	private Dictionary<string, (ArmedScript Script, long Revision)> _publishedScripts = [];
	private int _scriptListQueued;
	private readonly IDisposable _scriptHistorySetting;
	private int _publishedKeptRuns;

	/// <summary>The session's armed scripts.</summary>
	internal ArmedScripts Scripts { get; }

	// Wakes go only through admitted input, so a drain's freeze leaves them saved for after the restart. They stay saved
	// until the agent has accepted their turn, and a turn that could not be sent is tried again at the next status change.
	private IdleTurnDelivery<ScriptWakesDue> CreateScriptWakes(Action<bool, Action> acceptInput) => new(
		Status,
		new HashSet<SessionStatus> { SessionStatus.Idle, SessionStatus.Waiting, SessionStatus.Watching },
		_ => {
			acceptInput(false, () => Scripts.Deliver(wakes => SendAgentInput(ScriptWakeTurn(wakes))));
			return Task.CompletedTask;
		},
		(due, ex) => {
			_scriptWakes.Hold(due);
			Notify("error", $"Weavie couldn't wake the agent for its scripts, and tries again when the agent's status changes: {ex.Message}");
		});

	private ArmedScripts CreateScripts(
		ScriptPort port, SessionServices services, CapabilityRegistryHost registry, string workspaceRoot, ScriptLibrary library) {
		var workspace = WorkspaceId.ForPath(workspaceRoot);
		var files = new LocalFileSystem();
		var scripts = new ArmedScripts(new ScriptEnvironment {
			Sources = new ScriptSourceArchive(workspaceRoot, WeaviePaths.WorkspaceScriptSourcesDir(workspace)),
			Store = new ArmedScriptStore(files, WeaviePaths.WorkspaceArmedScriptsFile(workspace)),
			Credentials = new RegistryScriptCredentials(registry, Agent.Session as IStructuredAgentBlocks ?? NoStructuredAgentBlocks.Instance),
			Process = services.ScriptProcess(WeaviePaths.WorkspaceDir(workspace)),
			Time = services.Time,
			Library = library,
			CopiesFolder = WeaviePaths.WorkspaceScriptCopiesDir(workspace),
			WorkingDirectory = workspaceRoot,
			KeptRuns = () => services.Settings.RequireInt(ScriptSettings.KeptRuns),
		}, port);
		scripts.Changed += PublishScriptsSoon;
		void ObserveLive() => Status.ObserveScriptsLive(() => scripts.Snapshot().Any(script => script.Live));
		scripts.Changed += ObserveLive;
		ObserveLive();
		Agent.Session.HistoryCut += keepsBeforeTurn => _ = Background.Run(ct => keepsBeforeTurn is { } turn
			? scripts.EndArmedFromAsync(turn, ct)
			: scripts.EndAllAsync("the conversation was cleared", ct));
		return scripts;
	}

	// One section per script, its wakes in the order they came.
	private static AgentTurnSubmission ScriptWakeTurn(IReadOnlyList<ScriptWake> wakes) {
		var scripts = wakes.GroupBy(wake => wake.ScriptName, StringComparer.Ordinal).ToList();
		return AgentTurnSubmission.Prompt(string.Join("\n\n", scripts.Select(script =>
			$"[{script.Key}]\n{string.Join("\n\n", script.Select(wake => wake.Text))}"))) with {
			Origin = new AgentTurnOrigin.Script([.. scripts.Select(script => script.Key)]),
		};
	}

	// Bursts of changes publish once; each row's revision moves only when that script changed.
	private void PublishScriptsSoon() {
		if (Interlocked.Exchange(ref _scriptListQueued, 1) != 0) return;
		_ = Background.Run(async _ => {
			await Task.Yield();
			Volatile.Write(ref _scriptListQueued, 0);
			lock (_scriptListGate) {
				var scripts = Scripts.Snapshot();
				int limit = Scripts.KeptRuns;
				State.SetVersioned("scripts", "list", "list", WireJson.Default.ScriptListMessage, revision => {
					Dictionary<string, (ArmedScript, long)> published = [];
					var items = scripts.Select(script => {
						long changed = _publishedKeptRuns == limit && _publishedScripts.TryGetValue(script.Id, out var known) && ReferenceEquals(known.Script, script) ? known.Revision : revision;
						published[script.Id] = (script, changed);
						return ScriptProtocol.Item(script, changed);
					}).ToList();
					_publishedScripts = published;
					_publishedKeptRuns = limit;
					return new ScriptListMessage(items);
				});
			}
		});
	}

	private void NotifyScripts(string text) {
		if (Agent.Structured is { } structured) structured.Notice(text);
		else Notify("warn", text);
	}

	private async Task DisposeScriptsAsync() {
		try {
			_scriptHistorySetting.Dispose();
			await Scripts.DisposeAsync().ConfigureAwait(false);
		} finally {
			_scriptWakes.Dispose();
		}
	}

	// A wake is saved before it is queued, so the delivery carries no data: it sends whatever is saved.
	private sealed class ScriptWakesDue {
		public static ScriptWakesDue Instance { get; } = new();
	}

	// Built before the scripts it serves, as the registry offering them is; it reads them once the session exists.
	private sealed class ScriptPort(HostSession session) : IScriptHost, IScriptRegistry {
		public long CurrentTurnId() => session.Agent.Session.CurrentTurn;

		public void QueueWake(ScriptWake wake) => session._scriptWakes.Queue(ScriptWakesDue.Instance);

		public void Notify(string text) => session.NotifyScripts(text);

		public Task<ArmedScript> ArmAsync(ScriptArming arming, CancellationToken ct) => session.Scripts.ArmAsync(arming, ct);

		public Task<ArmedScript> ArmFromLibraryAsync(LibraryScriptArming arming, CancellationToken ct) => session.Scripts.ArmFromLibraryAsync(arming, ct);

		public IReadOnlyList<ArmedScript> Snapshot() => session.Scripts.Snapshot();

		public ScriptLibrary Library => session.Scripts.Library;
	}
}
