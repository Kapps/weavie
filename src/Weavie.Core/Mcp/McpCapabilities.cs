using Weavie.Core.Agents;
using Weavie.Core.Commands;
using Weavie.Core.Configuration;
using Weavie.Core.Connectors;
using Weavie.Core.Editor;
using Weavie.Core.Layout;
using Weavie.Core.Review.Hints;
using Weavie.Core.Sessions;
using Weavie.Core.Usage;
using Weavie.Core.Workflows;
using Weavie.Scripts;

namespace Weavie.Core.Mcp;

/// <summary>What a registry <see cref="McpServer"/> offers the model: the stores and sinks behind its tools.</summary>
public sealed record McpCapabilities {
	/// <summary>The account for model work caused by this session.</summary>
	public required IModelAccount ModelAccount { get; init; }

	/// <summary>Whether the registry also advertises the IDE RPC tools (open editors, selection, diagnostics).</summary>
	public required bool ExposeIdeTools { get; init; }

	/// <summary>
	/// The repo whose overlay holds repo settings: the one every reader resolves them against, not the session's
	/// own worktree.
	/// </summary>
	public required string SettingsWorkspaceRoot { get; init; }

	/// <summary>The settings tools over the store of the machine this server's sessions run on.</summary>
	public required SettingsTools SettingsTools { get; init; }

	/// <summary>The device the session belongs to, which answers the device settings and theme tools.</summary>
	public required IDevice Device { get; init; }

	/// <summary>The layout store behind the layout tools.</summary>
	public required LayoutStore Layout { get; init; }

	/// <summary>The editor's active file and selection.</summary>
	public required EditorStore Editor { get; init; }

	/// <summary>The dispatcher behind the command tools.</summary>
	public required CommandDispatcher Commands { get; init; }

	/// <summary>The effective keybindings listed beside commands.</summary>
	public required KeybindingStore Keybindings { get; init; }

	/// <summary>The other sessions on the host.</summary>
	public required ISessionPeers Sessions { get; init; }

	/// <summary>The agents that can be consulted.</summary>
	public required AgentConsultation Agents { get; init; }

	/// <summary>Runs connector calls through the host's helper agent.</summary>
	public required IConnectorCalls Connectors { get; init; }

	/// <summary>Where review hints are reported.</summary>
	public required IReviewHintSink ReviewHints { get; init; }

	/// <summary>Reads the files walkthroughs cite.</summary>
	public required WalkthroughCapture Walkthroughs { get; init; }

	/// <summary>The session's workflows and run.</summary>
	public required IWorkflowRegistry Workflows { get; init; }

	/// <summary>The session's armed scripts.</summary>
	public required IScriptRegistry Scripts { get; init; }
}
