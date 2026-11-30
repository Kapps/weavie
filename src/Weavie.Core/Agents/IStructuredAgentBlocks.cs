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
