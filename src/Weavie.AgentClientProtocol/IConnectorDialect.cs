using System.Text.Json;
using System.Text.Json.Nodes;
using Weavie.Core.Connectors;
using Weavie.Core.Json;

namespace Weavie.AgentClientProtocol;

/// <summary>What a connector call needs that differs per agent; an agent with none can't serve connector calls.</summary>
internal interface IConnectorDialect {
	/// <summary>The session mode in which every connector call raises a permission request.</summary>
	string GateModeId { get; }

	/// <summary>
	/// The <c>_meta</c> a new or forked helper session is opened with, so no permission rule of the user's own agent
	/// settings allows a tool without asking.
	/// </summary>
	JsonObject SessionMeta();

	/// <summary>How long the agent keeps a session's prompt cache.</summary>
	TimeSpan CacheLifetime { get; }

	/// <summary>The session's connectors, read with no model turn.</summary>
	Task<IReadOnlyList<ConnectorServer>> StatusAsync(AcpConnectorSession session, CancellationToken ct);

	/// <summary>The full name of the tool a tool call or permission request's <paramref name="toolCall"/> runs, when it says.</summary>
	string? ToolName(JsonElement toolCall);

	/// <summary>Whether <paramref name="tool"/> is the agent's own step that finds a connector's tools, run with no approval.</summary>
	bool IsToolLookup(string tool);
}

/// <summary>Finds the dialect for the agent an <c>initialize</c> result names.</summary>
internal static class ConnectorDialects {
	public static IConnectorDialect? For(JsonElement initialized) =>
		initialized.TryGetProperty("agentInfo", out var info) && info.GetStringOrNull("name") == ClaudeConnectorDialect.AgentName
			? ClaudeConnectorDialect.Instance
			: null;
}
