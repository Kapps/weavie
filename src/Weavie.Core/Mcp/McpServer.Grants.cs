using Weavie.Core.Sessions;
using Weavie.Workflows;

namespace Weavie.Core.Mcp;

public sealed partial class McpServer {
	private readonly Lock _grantsGate = new();
	private readonly HashSet<RegistryGrant> _grants = [];

	/// <summary>Registers a distinct credential whose stage tools are captured at call admission.</summary>
	public CapabilityRegistryGrant CreateGrant(Func<WorkflowStageCall?> stageCall) =>
		AddGrant(() => new CapabilityRegistryGrant(this, AgentSessionCredential.Create(), stageCall, _sessions, consults: true));

	/// <summary>Registers the credential of a headless conversation, which can't consult another agent.</summary>
	public CapabilityRegistryGrant CreateHeadlessGrant(Func<WorkflowStageCall?> stageCall) =>
		AddGrant(() => new CapabilityRegistryGrant(this, AgentSessionCredential.Create(), stageCall, _sessions, consults: false));

	/// <summary>Registers a distinct credential that calls as the session's side session <paramref name="conversationId"/>.</summary>
	public CapabilityRegistryGrant CreateSideGrant(string conversationId) =>
		AddGrant(() => new CapabilityRegistryGrant(this, AgentSessionCredential.Create(), () => null, _sessions.Side(conversationId), consults: true));

	/// <summary>Registers one script run's credential, which calls as the main conversation; dispose it when the run ends.</summary>
	public ScriptRegistryGrant CreateScriptGrant(ScriptCaller caller) {
		ArgumentNullException.ThrowIfNull(caller);
		return AddGrant(() => new ScriptRegistryGrant(this, _workflows.CaptureStageCall, _sessions, caller));
	}

	private T AddGrant<T>(Func<T> create) where T : RegistryGrant {
		lock (_grantsGate) {
			ObjectDisposedException.ThrowIf(_disposed != 0, this);
			var grant = create();
			_grants.Add(grant);
			return grant;
		}
	}

	internal void RemoveGrant(RegistryGrant grant) {
		lock (_grantsGate) _grants.Remove(grant);
	}
}
