using Weavie.Core.Agents;
using Weavie.Scripts;

namespace Weavie.Core.Mcp;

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
