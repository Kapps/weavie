using System.Text.Json;
using Weavie.Core.Agents;
using Weavie.Core.Commands;
using Weavie.Core.Configuration;
using Weavie.Core.Editor;
using Weavie.Core.FileSystem;
using Weavie.Core.Layout;
using Weavie.Core.Mcp;
using Weavie.Core.Review.Hints;
using Weavie.Core.Scripts;
using Weavie.Core.Sessions;
using Weavie.Core.Theming;
using Weavie.Core.Workflows;
using Weavie.Scripts;
using Weavie.Workflows;
using Xunit;

namespace Weavie.Core.Tests;

/// <summary>
/// Test factory for the MCP servers. Production constructors require every dependency explicitly
/// (optional parameters are banned — see the WV0001 analyzer), so tests construct through here and
/// pass only the subset they care about. Defaults are allowed here because the analyzer does not apply
/// to test projects.
/// </summary>
internal static class TestMcp {
	/// <summary>Builds the IDE server over <paramref name="editor"/>, or over an empty editor store.</summary>
	internal static McpServer Ide(
		string authToken, IDiffPresenter presenter, IReadOnlyList<string> workspaceFolders, EditorStore? editor = null) =>
		McpServer.Ide(authToken, presenter, workspaceFolders, "weavie", editor ?? new EditorStore());

	/// <summary>Builds a registry server whose unspecified stores are isolated in-memory ones.</summary>
	internal static McpServer Server(
		string authToken,
		IDiffPresenter presenter,
		IReadOnlyList<string> workspaceFolders,
		SettingsStore settings,
		string? settingsWorkspaceRoot = null,
		bool exposeIdeTools = false,
		LayoutStore? layout = null,
		EditorStore? editor = null,
		CommandDispatcher? commands = null,
		KeybindingStore? keybindings = null,
		ISessionPeers? sessions = null,
		AgentConsultation? agents = null,
		IReviewHintSink? reviewHints = null,
		IWorkflowRegistry? workflows = null,
		IDevice? device = null,
		WalkthroughCapture? walkthroughs = null,
		IScriptRegistry? scripts = null,
		Weavie.Core.Connectors.IConnectorCalls? connectors = null) {
		var defaults = Defaults(settings, settingsWorkspaceRoot ?? workspaceFolders[0]);
		return new McpServer(authToken, presenter, workspaceFolders, "weavie", defaults with {
			ExposeIdeTools = exposeIdeTools,
			Layout = layout ?? defaults.Layout,
			Editor = editor ?? defaults.Editor,
			Commands = commands ?? defaults.Commands,
			Keybindings = keybindings ?? defaults.Keybindings,
			Sessions = sessions ?? defaults.Sessions,
			Agents = agents ?? defaults.Agents,
			ReviewHints = reviewHints ?? defaults.ReviewHints,
			Workflows = workflows ?? defaults.Workflows,
			Device = device ?? defaults.Device,
			Walkthroughs = walkthroughs ?? defaults.Walkthroughs,
			Scripts = scripts ?? defaults.Scripts,
			Connectors = connectors ?? defaults.Connectors,
		});
	}

	/// <summary>Builds a provider-neutral capability registry with isolated stores.</summary>
	internal static CapabilityRegistryHost Registry(
		string authToken,
		IDiffPresenter presenter,
		IReadOnlyList<string> workspaceFolders,
		SettingsStore settings,
		IScriptRegistry? scripts = null) {
		var defaults = Defaults(settings, workspaceFolders[0]);
		return new(new AgentSessionCredential { Token = authToken }, presenter, workspaceFolders, "weavie", defaults with { Scripts = scripts ?? defaults.Scripts });
	}

	// A registry over isolated stores and refusing sinks, without the IDE tools.
	private static McpCapabilities Defaults(SettingsStore settings, string settingsWorkspaceRoot) {
		var fileSystem = new InMemoryFileSystem();
		var commands = CoreCommands.CreateRegistry();
		return new() {
			ExposeIdeTools = false,
			ModelAccount = Weavie.Core.Usage.ModelDispatch.Workspace.Account,
			SettingsWorkspaceRoot = settingsWorkspaceRoot,
			SettingsTools = new SettingsTools(settings, "test-machine"),
			Device = HomeDevice(settings, "test-device"),
			Layout = new LayoutStore(fileSystem, LayoutPanes.CreateRegistry(), "/layout.json"),
			Editor = new EditorStore(),
			Commands = new CommandDispatcher(commands),
			Keybindings = new KeybindingStore(commands, Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json"), enableWatcher: false),
			Sessions = NoSessionPeers.Instance,
			Agents = AgentConsultation.None,
			Connectors = Weavie.Core.Connectors.ConnectorCalls.None,
			ReviewHints = ReviewHintSink.None,
			Walkthroughs = new WalkthroughCapture(fileSystem, settingsWorkspaceRoot, _ => false),
			Workflows = WorkflowRegistry.None,
			Scripts = ScriptRegistry.None,
		};
	}

	/// <summary>A device home over <paramref name="settings"/> and isolated theme overrides, showing dark.</summary>
	internal static HomeDevice HomeDevice(SettingsStore settings, string name) => new(
		new SettingsTools(settings, name),
		new ThemeTools(settings, new ThemeOverridesStore(new InMemoryFileSystem(), "/theme-overrides.json"), new TestScreen { Showing = "dark" }, name),
		new KeybindingStore(CoreCommands.CreateRegistry(), Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json"), enableWatcher: false));

	/// <summary>The JSON-RPC response carried by an MCP event-stream reply (the event with an <c>id</c>).</summary>
	internal static async Task<JsonDocument> ReadResponseAsync(HttpResponseMessage response) {
		Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
		string body = await response.Content.ReadAsStringAsync();
		foreach (string block in body.Split("\n\n", StringSplitOptions.RemoveEmptyEntries)) {
			var document = JsonDocument.Parse(block.Split('\n').Single(line => line.StartsWith("data: ", StringComparison.Ordinal))[6..]);
			if (document.RootElement.TryGetProperty("id", out _)) return document;
			document.Dispose();
		}
		throw new InvalidOperationException($"No JSON-RPC response in: {body}");
	}
}
