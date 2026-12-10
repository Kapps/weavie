using Weavie.Core.Agents;
using Weavie.Core.Sessions;
using Weavie.Core.Usage;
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

	private ModelDispatch? _turn;
	private readonly Lock _usageGate = new();
	private readonly Dictionary<string, UsageOwner> _children = [];

	/// <summary>Tracks work sharing this credential while the host cannot distinguish its MCP calls from the parent's.</summary>
	public void ShareUsage(string child, UsageOwner owner) { lock (_usageGate) _children[child] = owner; }

	/// <summary>Releases a producer after its work ends.</summary>
	public void ReleaseUsage(string child) { lock (_usageGate) _children.Remove(child); }

	/// <summary>Binds calls from this credential to the initiating turn until the next dispatch.</summary>
	public ModelDispatch BeginTurn(AgentTurnSubmission submission, bool stageConversation) {
		var owner = submission.Origin is AgentTurnOrigin.Workflow workflow ? new UsageOwner(workflow.Run, workflow.Visit)
			: stageConversation ? base.Caller(CaptureStage()).Owner : UsageOwner.Outside;
		var dispatch = new ModelDispatch(Account, owner, "Agent turn");
		Volatile.Write(ref _turn, dispatch);
		return dispatch;
	}

	internal override ModelDispatch Caller(WorkflowStageCall? stage) {
		var turn = Volatile.Read(ref _turn) ?? base.Caller(stage);
		lock (_usageGate) {
			if (_children.Values.All(owner => owner == turn.Owner)) return turn;
			return turn with {
				Owner = _children.Values.All(owner => owner.Run == turn.Owner.Run) && turn.Owner.Run is not null
				? new(turn.Owner.Run, 0) : new(null, -1)
			};
		}
	}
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
	private readonly ModelDispatch _usage;

	internal ScriptRegistryGrant(McpServer server, Func<WorkflowStageCall?> stage, ISessionPeers sessions, ScriptCaller caller)
		: base(server, AgentSessionCredential.Create(), stage, sessions) {
		_caller = caller;
		var initiator = ModelDispatch.Caller;
		_usage = ReferenceEquals(initiator.Account, Account) ? initiator : new(Account, new(null, -1), "Armed script");
		Channel = new DirectAgentBlocks(caller.Blocks, () => Live);
	}

	internal override AgentBlockChannel Channel { get; }
	internal override ModelDispatch Caller(WorkflowStageCall? stage) => _usage;
	internal override IRegistryCallLog Calls => _caller.Run;
	internal override bool Connects => false;
	internal override bool Consults => true;
	private protected override bool DrainsOnRevoke => true;

	private protected override void Revoked() {
	}
}
