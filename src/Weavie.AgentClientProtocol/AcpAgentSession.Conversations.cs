using Weavie.Core.Agents;
using Weavie.Core.Sessions;

namespace Weavie.AgentClientProtocol;

public sealed partial class AcpAgentSession : IStructuredAgentConversations {
	private bool _clearing;

	/// <inheritdoc/>
	public Task<IAgentConversation> OpenFreshAsync(AgentConversationBinding binding, CancellationToken ct) =>
		OpenOwnedAsync(binding, null, primary => NewChild(primary, primary, fork: false, binding), ct);

	/// <inheritdoc/>
	public Task<IAgentConversation> OpenForkAsync(AgentConversationBinding binding, CancellationToken ct) =>
		OpenOwnedAsync(binding, null, primary => NewChild(primary, primary, fork: true, binding), ct);

	/// <summary>Forks the owned conversation <paramref name="source"/> as it stands, starting from its controls.</summary>
	internal Task<IAgentConversation> ForkOwnedAsync(AcpConversation source, AgentConversationBinding binding, CancellationToken ct) =>
		OpenOwnedAsync(binding, source, primary => NewChild(primary, source, fork: true, binding), ct);

	/// <inheritdoc/>
	public async Task<IAgentConversation?> RestoreAsync(AgentConversationBinding binding, CancellationToken ct) {
		ArgumentNullException.ThrowIfNull(binding);
		AcpConversationState? kept;
		bool restorable;
		lock (_turnTransitionGate) {
			kept = binding.Owner is { } key ? _sideConversations.Values.FirstOrDefault(state => state.Owner == key && Continuable(state)) : null;
			restorable = (_runtime.Features.Load || _runtime.Features.Resume) && !(kept?.SessionId is { } id && _runtime.Bound(id));
			if (kept is null || !restorable) Forget(owner => owner == binding.Owner);
		}
		if (kept is null || !restorable) {
			await binding.Tools.DisposeAsync().ConfigureAwait(false);
			return kept is null ? null : throw new InvalidOperationException($"{_definition.Name} cannot restore this conversation in its current process.");
		}
		return await OpenOwnedAsync(binding, null,
			_ => new(AcpConversationHandoff.Fresh(kept), AcpConversationOpening.Continue, AcpConversationRole.Independent), ct).ConfigureAwait(false);
	}

	/// <inheritdoc/>
	public void Forget(Func<AgentConversationKey, bool> owners) {
		ArgumentNullException.ThrowIfNull(owners);
		lock (_turnTransitionGate) {
			var live = _runtime.Conversations.Select(conversation => conversation.ConversationId).ToHashSet(StringComparer.Ordinal);
			foreach (var state in _sideConversations.Values.Where(state => state.Owner is { } owner && owners(owner) && !live.Contains(state.ConversationId)).ToArray()) {
				ForgetKept(state);
			}
		}
	}

	private void ForgetKept(AcpConversationState state) {
		_sessions.Forget(_definition.Id, _context.Workspace, state.ConversationId);
		_primary.Publish(SideMessage(Side(state), "side-conversation-closed", "closed"));
		_sideConversations.Remove(state.ConversationId);
	}

	// A new conversation replaces any its owner kept before; its card sits after main's current turn.
	private AcpConversationSpec NewChild(AcpConversation primary, AcpConversation source, bool fork, AgentConversationBinding binding) {
		if (fork) EnsureForkSupport();
		if (binding.Owner is { } key) Forget(owner => owner == key);
		var spec = ChildSpec(primary, source, fork, binding.Title, AcpConversationRole.Independent);
		return spec with { Seed = spec.Seed with { Continuation = spec.Seed.Continuation with { Owner = binding.Owner } } };
	}

	// Opens a conversation whose controls start from source's, or main's when it has none.
	private async Task<IAgentConversation> OpenOwnedAsync(
		AgentConversationBinding binding, AcpConversation? source, Func<AcpConversation, AcpConversationSpec> spec, CancellationToken ct) {
		ArgumentNullException.ThrowIfNull(binding);
		AcpConversationHandle? handle = null;
		bool restoring = false;
		try {
			ct.ThrowIfCancellationRequested();
			AcpConversation primary;
			lock (_turnTransitionGate) {
				EnsureConversationAdmission();
				primary = _primary;
			}
			await primary.WaitUntilReadyAsync(ct).ConfigureAwait(false);
			if (source is not null) await source.WaitUntilReadyAsync(ct).ConfigureAwait(false);
			var overrides = binding.ControlHold.Values();
			lock (_turnTransitionGate) {
				EnsureConversationAdmission();
				ct.ThrowIfCancellationRequested();
				if (!primary.Live || !primary.Ready) throw new InvalidOperationException("The conversation was replaced while opening owned work.");
				if (source is { Live: false }) throw new InvalidOperationException("The conversation to fork ended while opening owned work.");
				if (!_runtime.Features.Close) throw new InvalidOperationException($"{_definition.Name} cannot close independently owned conversations.");
				var opening = spec(primary);
				restoring = opening.Seed.Continuation.SessionId is not null;
				var controls = (source ?? primary).Snapshot.Axes.ToDictionary(axis => axis.Id, axis => axis.Value, StringComparer.Ordinal);
				foreach (var (axis, value) in overrides) controls[axis] = value;
				handle = StartOwned(opening, binding with { ControlHold = new CapturedControls(controls) });
			}
			await handle.Conversation.WaitUntilReadyAsync(ct).ConfigureAwait(false);
			return handle;
		} catch {
			if (handle is null) await binding.Tools.DisposeAsync().ConfigureAwait(false);
			else if (restoring && ct.IsCancellationRequested) {
				// Its owner stopped waiting, as when the session unloads; the conversation stays kept for the next load.
				lock (_turnTransitionGate) Suspend(handle.Conversation, "Restore cancelled.");
			} else {
				var closing = handle.DisposeAsync();
				if (!ct.IsCancellationRequested) await closing.ConfigureAwait(false);
			}
			throw;
		}
	}

	private static AcpConversationSpec ChildSpec(AcpConversation primary, AcpConversation source, bool fork, string prompt, AcpConversationRole role) {
		var continuation = NewContinuation(Guid.NewGuid().ToString("N"), primary.TurnNumber, prompt, fork && source.GuidanceSent)
			with { FreshAside = role == AcpConversationRole.Side && !fork };
		var opening = fork && source.HasHistory ? new ForkFromOpening(source, MessageId: null) : AcpConversationOpening.Continue;
		return new(AcpConversationHandoff.Fresh(continuation), opening, role);
	}

	private AcpConversationHandle StartOwned(AcpConversationSpec spec, AgentConversationBinding binding) {
		lock (_turnTransitionGate) {
			EnsureConversationAdmission();
			var side = Side(spec.Seed.Continuation);
			AcpConversationPort port = spec.Role == AcpConversationRole.Side ? new SidePort(this, side) : new IndependentPort(this, side);
			var conversation = _runtime.Create(spec, port, binding);
			var handle = new AcpConversationHandle(this, _runtime, conversation, Output.View(_definition.Id, side.ConversationId));
			if (spec.Role == AcpConversationRole.Side) _sides.Add(side.ConversationId, handle);
			try {
				var request = spec.Seed.Pending.FirstOrDefault();
				if (spec.Seed.Continuation.SessionId is null) conversation.Publish(SideMarker(side, spec.Opening is ForkFromOpening ? "forking" : "opening") with {
					Summary = conversation.Independent ? binding.Title : request?.WalkthroughTopic ?? AsideLabel(spec.Seed.Continuation),
					Category = conversation.Independent ? AgentWorkflowRail.ConversationCategory : request?.WalkthroughTopic is null ? null : WalkthroughCategory,
					Anchor = request?.Anchor,
					ReviewConceptId = request?.ReviewConceptId,
				});
				_runtime.Open(conversation, _runtime.Process!);
			} catch (Exception error) {
				conversation.Terminate(error);
			}
			return handle;
		}
	}

	private sealed class CapturedControls(IReadOnlyDictionary<string, string> controls) : IAgentControlHold {
		public IReadOnlyDictionary<string, string> Values() => controls;
	}

	private void EnsureConversationAdmission() {
		ObjectDisposedException.ThrowIf(_disposed, this);
		if (_primary.Rewinding) throw new InvalidOperationException("Wait for the rewind to finish.");
		if (_clearing) throw new InvalidOperationException("Wait for the conversation to clear.");
		if (_storageFailed) throw new InvalidOperationException("The conversation archive has failed. Restart the session before opening new work.");
	}

	// Independently owned work is kept for its owner to restore, as an aside is for a reply, until the owner closes it.
	private sealed class IndependentPort(AcpAgentSession owner, SideConversation side)
		: NestedPort(owner, owner._runtime, side.ConversationId, side.AnchorTurnNumber) {
		private bool _kept = true;

		protected override void Store(AcpConversationState state, IReadOnlyList<AgentPaneMessage> messages, AcpBlockWrite? block) {
			if (!_kept || state.Owner is null) {
				Owner._sessions.Commit(Owner._definition.Id, Owner._context.Workspace, null, messages, block);
				return;
			}
			Owner._sessions.Commit(Owner._definition.Id, Owner._context.Workspace, state, messages, block);
			Owner._sideConversations[state.ConversationId] = state;
		}

		protected override void OnForget(AcpConversationState state) {
			_kept = false;
			Owner.ForgetKept(state);
		}

		protected override bool OnFail(Exception error) =>
			error is IOException or AcpProtocolException or AcpSessionStoreException && Runtime.Fail(error);

		protected override void OnSettled(AcpConversationState state, bool terminal) {
			if (terminal) OnEmit(state, new AgentPaneMessage { Type = "side-conversation-failed", ProviderId = Runtime.Definition.Id, Status = "failed" });
		}

	}
}
