using Weavie.Core.Inference;
using Weavie.Core.Mcp;
using Weavie.Core.Usage;

namespace Weavie.AgentClientProtocol;

// The harness owns this model work. ACP doesn't establish whether it also appears in the parent's receipt.
internal sealed class AcpDelegatedUsage {
	private readonly ModelDispatch _dispatch;
	private ModelAttempt _attempt;
	private readonly CapabilityRegistryGrant _grant;
	private readonly Lock _gate = new();

	public AcpDelegatedUsage(ModelDispatch dispatch, string provider, CapabilityRegistryGrant grant) {
		_dispatch = dispatch;
		_grant = grant;
		_attempt = new(Guid.NewGuid().ToString("N"), dispatch.Owner, dispatch.Activity, new(provider, null, "", false), "pending", null);
		dispatch.Account.Record(_attempt);
		grant.ShareUsage(_attempt.Id, dispatch.Owner);
	}

	public void Observe(long? tokens, bool final) {
		lock (_gate) {
			if (_attempt.State != "pending" && !final) return;
			var report = tokens is { } total ? new ModelReport(new InferenceUsage { TotalTokens = total }, null, null, null) { Provisional = !final } : _attempt.Report;
			_attempt = _attempt with { State = final ? "settled" : "pending", Report = report };
			_dispatch.Account.Record(_attempt);
			if (final) _grant.ReleaseUsage(_attempt.Id);
		}
	}

	public void Abandon() {
		lock (_gate) {
			if (_attempt.State != "pending") return;
			_attempt = _attempt with { State = "unresolved" };
			_dispatch.Account.Record(_attempt);
			_grant.ReleaseUsage(_attempt.Id);
		}
	}
}
