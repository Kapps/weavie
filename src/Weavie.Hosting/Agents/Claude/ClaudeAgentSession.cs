using Weavie.Core;
using Weavie.Core.Agents;
using Weavie.Core.Agents.Claude;
using Weavie.Core.Configuration;
using Weavie.Core.Editor;
using Weavie.Core.Hooks;
using Weavie.Core.Mcp;
using Weavie.Core.Sessions;

namespace Weavie.Hosting.Agents.Claude;

/// <summary>A complete Claude provider session: CLI lifecycle, IDE integration, hooks, and capability registry.</summary>
public sealed class ClaudeAgentSession : ITerminalAgentSession {
	private readonly IAgentEventSink _events;
	private readonly ClaudeTerminalLifecycle _terminal;

	/// <summary>Creates and starts one worktree-scoped Claude integration for <paramref name="context"/>.</summary>
	public ClaudeAgentSession(AgentSessionContext context, ClaudeSessionStore sessions) {
		ArgumentNullException.ThrowIfNull(context);
		ArgumentNullException.ThrowIfNull(sessions);
		var (settings, workspace, registry) = (context.Settings, context.Workspace, context.Registry);
		_events = context.Events;
		Registry = registry;
		Ide = new ClaudeIdeIntegration(
			registry, context.DiffPresenter, [workspace], "weavie", settings, context.Editor, context.Runtime, context.Bindings.MainTurnContext,
			ObserveHook, ObserveDecision);
		Ide.Server.Log += Tagged("[mcp]");
		Ide.HookBridge.Observed += request => {
			Console.WriteLine($"[hook] {request.Event} {request.ToolName}");
			Console.Out.Flush();
		};
		Ide.HookBridge.Log += Tagged("[hook]");
		registry.Server.Log += Tagged("[registry]");
		_terminal = new ClaudeTerminalLifecycle(
			settings,
			workspace,
			sessions,
			new ClaudeTranscripts(context.FileSystem, ClaudeConfigPaths.ProjectsDirectory),
			new ClaudeLaunchConfiguration {
				Environment = Ide.EnvironmentVariables,
				McpConfigPath = Ide.WriteMcpConfigFile(),
				SettingsFilePath = Ide.WriteSettingsFile(),
				SystemPromptFile = () => Ide.WriteSystemPromptFile(context.ScriptLibrary),
			});
		Console.WriteLine(
			$"[weavie] IDE-MCP on 127.0.0.1:{Ide.Port}; registry on 127.0.0.1:{registry.Port}; "
			+ $"workspace {workspace}; lock {Ide.LockFilePath}");
		Console.Out.Flush();
	}

	/// <summary>Claude's provider-specific IDE and hook integration.</summary>
	public ClaudeIdeIntegration Ide { get; }

	/// <summary>The standard capability registry shared with the provider.</summary>
	public CapabilityRegistryHost Registry { get; }

	/// <summary>Always 0: Claude's terminal turns aren't numbered, and its rewinds can't be observed.</summary>
	public long CurrentTurn => 0;

	/// <inheritdoc/>
	public event Action<long?>? HistoryCut;

	/// <inheritdoc/>
	public AgentLaunch ResolveLaunch() => _terminal.ResolveLaunch();

	/// <inheritdoc/>
	public void SeedFirstTurn(AgentTurnSubmission turn) => _terminal.SeedFirstTurn(turn);

	/// <inheritdoc/>
	public void ObserveTerminalOutput(ReadOnlyMemory<byte> data) => _terminal.ObserveTerminalOutput(data);

	/// <inheritdoc/>
	public void ObserveTerminalInput(ReadOnlyMemory<byte> data) => _terminal.ObserveTerminalInput(data);

	/// <inheritdoc/>
	public void ObserveProcessExit(AgentProcessExit exit) => _terminal.ObserveProcessExit(exit);

	/// <inheritdoc/>
	public ValueTask DisposeAsync() => Ide.DisposeAsync();

	private AgentEventFeedback ObserveHook(HookRequest request) {
		try {
			_terminal.ObserveHook(request);
			if (request is { Event: HookEventKind.SessionStart, Source: "clear" }) HistoryCut?.Invoke(null);
			var locations = new List<AgentEditLocation>();
			foreach (var value in ClaudeHookEventAdapter.Adapt(request)) {
				locations.AddRange(_events.Observe(value).EditLocations);
			}
			return locations.Count == 0 ? AgentEventFeedback.None : new AgentEventFeedback { EditLocations = locations };
		} catch (Exception ex) {
			Console.WriteLine($"[hook] hook observer threw: {ex.Message}");
			Console.Out.Flush();
			return AgentEventFeedback.None;
		}
	}

	private void ObserveDecision(HookRequest request, HookDecision decision) {
		if (request.Event == HookEventKind.PermissionRequest) {
			_events.Observe(new AgentPermissionResolved(decision.Kind == HookDecisionKind.PassThrough));
		}
	}

	private static Action<string> Tagged(string tag) => line => {
		Console.WriteLine($"{tag} {line}");
		Console.Out.Flush();
	};
}
