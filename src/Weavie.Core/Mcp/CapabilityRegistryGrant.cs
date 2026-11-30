using Weavie.Core.Agents;
using Weavie.Core.Sessions;
using Weavie.Workflows;

namespace Weavie.Core.Mcp;

/// <summary>A conversation's revocable credential and stage-tool admission on the session's registry.</summary>
public sealed class CapabilityRegistryGrant : RegistryGrant {
	internal CapabilityRegistryGrant(McpServer server, AgentSessionCredential credential, Func<WorkflowStageCall?> stage, ISessionPeers sessions)
		: base(server, credential, stage, sessions) {
	}

	/// <summary>The owning conversation's block tool calls awaiting their rows.</summary>
	public AgentBlockClaims Blocks { get; } = new();

	internal override AgentBlockChannel Channel => Blocks;
	internal override IRegistryCallLog Calls => ConversationCallLog.Instance;

	private protected override void Revoked() => Blocks.Drain();
}

/// <summary>An armed script run's credential: its block calls apply at once and its calls are logged against the run.</summary>
public sealed class ScriptRegistryGrant : RegistryGrant {
	private readonly ScriptCaller _caller;

	internal ScriptRegistryGrant(McpServer server, Func<WorkflowStageCall?> stage, ISessionPeers sessions, ScriptCaller caller)
		: base(server, AgentSessionCredential.Create(), stage, sessions) {
		_caller = caller;
		Channel = new DirectAgentBlocks(caller.Blocks);
	}

	internal override AgentBlockChannel Channel { get; }
	internal override IRegistryCallLog Calls => _caller.Run;

	private protected override void Revoked() {
	}
}
