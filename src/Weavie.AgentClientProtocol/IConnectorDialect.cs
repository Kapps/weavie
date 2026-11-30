using System.Text.Json;
using Weavie.Core.Connectors;
using Weavie.Core.Json;

namespace Weavie.AgentClientProtocol;

/// <summary>What a connector call needs that differs per agent; an agent with none can't serve connector calls.</summary>
internal interface IConnectorDialect {
	/// <summary>The session mode in which every connector call raises a permission request.</summary>
	string GateModeId { get; }

	/// <summary>How long the agent keeps a session's prompt cache.</summary>
	TimeSpan CacheLifetime { get; }

	/// <summary>The session's connectors, read with no model turn.</summary>
	Task<IReadOnlyList<ConnectorServer>> StatusAsync(AcpConnectorSession session, CancellationToken ct);

	/// <summary>Whether the permission request's <paramref name="toolCall"/> calls <paramref name="tool"/>.</summary>
	bool IsTarget(JsonElement toolCall, string tool);
}

/// <summary>Finds the dialect for the agent an <c>initialize</c> result names.</summary>
internal static class ConnectorDialects {
	public static IConnectorDialect? For(JsonElement initialized) =>
		initialized.TryGetProperty("agentInfo", out var info) && info.GetStringOrNull("name") == ClaudeConnectorDialect.AgentName
			? ClaudeConnectorDialect.Instance
			: null;
}
