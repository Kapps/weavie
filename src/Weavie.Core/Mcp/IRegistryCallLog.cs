using Weavie.Core.Agents;
using Weavie.Core.Scripts;

namespace Weavie.Core.Mcp;

/// <summary>What a grant's calls are recorded against, and how its caller wakes the agent.</summary>
public interface IRegistryCallLog {
	/// <summary>Records a finished call; its arguments are never kept.</summary>
	void Record(ScriptCall call);

	/// <summary>Queues one agent turn carrying <paramref name="text"/>; false when the caller's script is no longer live.</summary>
	bool Wake(string text);
}

/// <summary>A conversation's calls: nothing is logged, and a conversation cannot wake itself.</summary>
public sealed class ConversationCallLog : IRegistryCallLog {
	/// <summary>The one instance.</summary>
	public static ConversationCallLog Instance { get; } = new();

	private ConversationCallLog() {
	}

	/// <inheritdoc/>
	public void Record(ScriptCall call) {
	}

	/// <inheritdoc/>
	public bool Wake(string text) => throw new ToolUnavailableException("Only an armed script can wake the agent.");
}

/// <summary>An armed script run calling the registry: where its calls and wakes go, and the blocks it changes.</summary>
/// <param name="Run">The run its calls and wakes are recorded against.</param>
/// <param name="Blocks">The primary conversation's blocks, changed at once.</param>
public sealed record ScriptCaller(IRegistryCallLog Run, IStructuredAgentBlocks Blocks);
