using Weavie.Core.Agents;
using Weavie.Core.Sessions;
using Weavie.Scripts;
using Weavie.Workflows;

namespace Weavie.Core.Mcp;

/// <summary>A conversation's revocable credential and stage-tool admission on the session's registry.</summary>
public sealed class CapabilityRegistryGrant : RegistryGrant {
	internal CapabilityRegistryGrant(McpServer server, AgentSessionCredential credential, Func<WorkflowStageCall?> stage, ISessionPeers sessions, bool consults)
		: base(server, credential, stage, sessions) {
		Consults = consults;
	}

	/// <summary>The owning conversation's block tool calls awaiting their rows.</summary>
	public AgentBlockClaims Blocks { get; } = new();

	internal override AgentBlockChannel Channel => Blocks;
	internal override IRegistryCallLog Calls => ConversationCallLog.Instance;
	internal override bool Connects => true;
	internal override bool Consults { get; }
	private protected override bool DrainsOnRevoke => false;

	private protected override void Revoked() => Blocks.Drain();
}

/// <summary>
/// An armed script run's credential, for HTTP calls only: its block calls apply at once, its calls are logged against
/// the run, and revoking it returns once every call it admitted has finished.
/// </summary>
public sealed class ScriptRegistryGrant : RegistryGrant {
	private readonly ScriptCaller _caller;

	internal ScriptRegistryGrant(McpServer server, Func<WorkflowStageCall?> stage, ISessionPeers sessions, ScriptCaller caller)
		: base(server, AgentSessionCredential.Create(), stage, sessions) {
		_caller = caller;
		Channel = new DirectAgentBlocks(caller.Blocks, () => Live);
	}

	internal override AgentBlockChannel Channel { get; }
	internal override IRegistryCallLog Calls => _caller.Run;
	internal override bool Connects => false;
	internal override bool Consults => true;
	private protected override bool DrainsOnRevoke => true;

	private protected override void Revoked() {
	}
}
