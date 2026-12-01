namespace Weavie.Core.Agents;

/// <summary>The blocks of a structured agent session's primary conversation, changed with no tool row of the agent's.</summary>
public interface IStructuredAgentBlocks {
	/// <summary>The primary conversation's current block <paramref name="id"/>.</summary>
	AgentBlock? Find(string id);

	/// <summary>The primary conversation's dashboard row <paramref name="id"/>.</summary>
	AgentPaneMessage? Dashboard(string id);

	/// <summary>Applies <paramref name="operation"/> now; false when the conversation is restarting or the operation no longer applies.</summary>
	bool Apply(AgentBlockOperation operation);
}

/// <summary>The blocks of a session whose agent has no pane to show them: every call is refused.</summary>
public sealed class NoStructuredAgentBlocks : IStructuredAgentBlocks {
	/// <summary>The one instance.</summary>
	public static NoStructuredAgentBlocks Instance { get; } = new();

	private NoStructuredAgentBlocks() {
	}

	/// <inheritdoc/>
	public AgentBlock? Find(string id) => throw AgentBlockClaims.Unbound();

	/// <inheritdoc/>
	public AgentPaneMessage? Dashboard(string id) => throw AgentBlockClaims.Unbound();

	/// <inheritdoc/>
	public bool Apply(AgentBlockOperation operation) => throw AgentBlockClaims.Unbound();
}
