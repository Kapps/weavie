using Weavie.Core.Agents;
using Weavie.Core.Sessions;

namespace Weavie.AgentClientProtocol;

/// <summary>
/// The only way one ACP conversation reaches its owner. Every call is inert once detached; a staged port publishes
/// nothing until its owner adopts the conversation, but still reports failure and the opened session.
/// </summary>
internal abstract class AcpConversationPort(Lock transitionGate, ConversationView view) : IAgentEventSink {

	public AgentPaneMessage? CompleteContent(string? threadId, string turnId, string itemId) {
		lock (transitionGate) return Publishing ? view.CompleteContent(threadId, turnId, itemId) : null;
	}

	/// <summary>This conversation's current block <paramref name="id"/>.</summary>
	public AgentBlock? Block(string id) {
		lock (transitionGate) return Detached ? null : view.Block(id);
	}

	/// <summary>This conversation's dashboard row <paramref name="id"/>.</summary>
	public AgentPaneMessage? Dashboard(string id) {
		lock (transitionGate) return Detached ? null : view.Dashboard(id);
	}

	/// <summary>Applies a claimed block operation and commits its rows; false when it no longer applies.</summary>
	public bool CommitBlock(AcpConversationState state, AgentBlockOperation operation, IReadOnlyList<AgentPaneMessage> rows) {
		lock (transitionGate) {
			long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
			if (!Publishing || AgentBlockRules.Apply(view.Block(operation.Id), operation, now) is not { } block) return false;
			if (operation is AgentBlockOperation.Pin) {
				string revision = Guid.NewGuid().ToString("N");
				block = block with { FindingRevision = revision };
				rows = [.. rows.Select(row => row with {
					FindingRevision = revision, Summary = block.Title, CompletedAtMs = now,
				})];
			}
			OnCommitBlock(state, block, operation.Sources, rows);
			return true;
		}
	}

	protected ConversationView View => view;

	internal bool Detached { get; private set; }
	private bool Publishing => !Detached && !Staged;

	public AgentEventFeedback Observe(AgentEvent value) {
		lock (transitionGate) return Publishing ? OnObserve(value) : AgentEventFeedback.None;
	}

	public void Emit(AcpConversationState state, AgentPaneMessage message) {
		lock (transitionGate) if (Publishing) OnEmit(state, message);
	}

	public void Save(AcpConversationState state, IReadOnlyList<AgentPaneMessage> messages) {
		lock (transitionGate) if (Publishing) OnSave(state, messages);
	}

	public void ControlsChanged() {
		lock (transitionGate) if (Publishing) OnControlsChanged();
	}

	public void UsageChanged(AgentUsageSnapshot snapshot) {
		lock (transitionGate) if (Publishing) OnUsageChanged(snapshot);
	}

	public void QueueChanged(IReadOnlyList<AgentTurnSubmission> queue) {
		lock (transitionGate) if (Publishing) OnQueueChanged(queue);
	}

	/// <summary>Reports accepted submissions discarded before delivery.</summary>
	public void SubmissionsDropped(IReadOnlyList<AgentTurnSubmission> dropped) {
		lock (transitionGate) {
			if (!Publishing || dropped.Count == 0) return;
			OnObserve(new AgentSubmissionsDropped());
			OnSubmissionsDropped(dropped);
		}
	}

	/// <summary>Reports that the conversation has no work left; <paramref name="terminal"/> when it cannot continue.</summary>
	public void Settled(AcpConversationState state, bool terminal) {
		lock (transitionGate) if (Publishing) OnSettled(state, terminal);
	}

	/// <summary>Returns whether the process owner took <paramref name="error"/>; otherwise the conversation fails alone.</summary>
	public bool Fail(Exception error) {
		lock (transitionGate) return !Detached && OnFail(error);
	}

	/// <summary>Reports that the provider session opened, before the conversation restores controls and turns ready.</summary>
	public void Opened() {
		lock (transitionGate) if (!Detached) OnOpened();
	}

	public void RestartProcess(AcpConversation conversation) {
		lock (transitionGate) if (Publishing) OnRestartProcess(conversation);
	}

	public AgentControlTargets ControlDefaults() {
		lock (transitionGate) return Publishing ? OnControlDefaults() : AgentControlTargets.None;
	}

	/// <summary>Reports the controls in effect once an opening conversation restored them, before it turns ready.</summary>
	public void ControlsRestored(IReadOnlyList<AgentControlAxis> opened, IReadOnlyList<AgentControlAxis> live, IReadOnlyCollection<string> held) {
		lock (transitionGate) if (Publishing) OnControlsRestored(opened, live, held);
	}

	public void RememberControl(string axis, IReadOnlyList<AgentControlAxis> live, IReadOnlyCollection<string> held) {
		lock (transitionGate) if (Publishing) OnRememberControl(axis, live, held);
	}

	public void ForgetControl(string axis, string value) {
		lock (transitionGate) if (Publishing) OnForgetControl(axis, value);
	}

	public void BackgroundChanged() {
		lock (transitionGate) if (Publishing) OnBackgroundChanged();
	}

	/// <summary>Creates the conversation of a subagent announced to this conversation; it publishes through its own port.</summary>
	public AcpConversation CreateSubagent(AcpConversationSpec spec, AgentConversationBinding binding) => OnCreateSubagent(spec, binding);

	public void Closed(AcpConversationState state) {
		lock (transitionGate) if (Publishing) OnClosed(state);
	}

	/// <summary>The owner closed this conversation, so nothing restores it later.</summary>
	public void Forget(AcpConversationState state) {
		lock (transitionGate) if (Publishing) OnForget(state);
	}

	public void Detach() {
		lock (transitionGate) Detached = true;
	}

	protected virtual bool Staged => false;

	protected virtual void OnOpened() { }
	protected virtual void OnClosed(AcpConversationState state) { }
	protected virtual void OnForget(AcpConversationState state) { }

	protected abstract AgentEventFeedback OnObserve(AgentEvent value);
	protected abstract void OnEmit(AcpConversationState state, AgentPaneMessage message);
	protected abstract void OnCommitBlock(AcpConversationState state, AgentBlock block, IReadOnlyDictionary<string, string> sources, IReadOnlyList<AgentPaneMessage> rows);
	protected abstract void OnSave(AcpConversationState state, IReadOnlyList<AgentPaneMessage> messages);
	protected abstract void OnControlsChanged();
	protected abstract void OnUsageChanged(AgentUsageSnapshot snapshot);
	protected abstract void OnQueueChanged(IReadOnlyList<AgentTurnSubmission> queue);
	protected abstract void OnSubmissionsDropped(IReadOnlyList<AgentTurnSubmission> dropped);
	protected abstract void OnSettled(AcpConversationState state, bool terminal);
	protected abstract bool OnFail(Exception error);
	protected abstract void OnRestartProcess(AcpConversation conversation);
	protected abstract AgentControlTargets OnControlDefaults();
	protected abstract void OnControlsRestored(IReadOnlyList<AgentControlAxis> opened, IReadOnlyList<AgentControlAxis> live, IReadOnlyCollection<string> held);
	protected abstract void OnRememberControl(string axis, IReadOnlyList<AgentControlAxis> live, IReadOnlyCollection<string> held);
	protected abstract void OnForgetControl(string axis, string value);
	protected abstract void OnBackgroundChanged();
	protected abstract AcpConversation OnCreateSubagent(AcpConversationSpec spec, AgentConversationBinding binding);
}

public sealed partial class AcpAgentSession {
	private abstract class OwnedPort(AcpAgentSession owner, AcpRuntime runtime, string? conversationId)
		: AcpConversationPort(runtime.TransitionGate, owner.Output.View(runtime.Definition.Id, conversationId)) {
		protected AcpAgentSession Owner => owner;
		protected AcpRuntime Runtime => runtime;

		protected abstract AgentPaneMessage? Prepare(AgentPaneMessage message);

		protected abstract void Store(AcpConversationState state, IReadOnlyList<AgentPaneMessage> messages, AcpBlockWrite? block);

		protected override void OnEmit(AcpConversationState state, AgentPaneMessage message) {
			if (Prepare(message) is not { } prepared) return;
			// A block lives while its reference row does, so retracting the row deletes the block too.
			if (View.RetractedItem(prepared) is { BlockId: { } id } item) {
				prepared = prepared with { BlockId = id, ItemType = item.ItemType, FindingRevision = item.FindingRevision };
				if (item.ItemType == AgentBlockReferences.FindingUpdate && View.Block(id) is not null
					&& View.Rows.LastOrDefault(row => row.Type == "item-completed" && row.BlockId == id && row != item) is { } retained) {
					Archive(() => {
						var block = retained.FindingRevision is { } revision
							? owner._sessions.ReadFindingRevision(runtime.Definition.Id, owner._context.Workspace, conversationId, id, revision)
							: AgentBlockReferences.UnrecordedFinding(retained);
						var restored = new AgentBlockState(runtime.Definition.Id, conversationId, block);
						owner.Output.WriteBlock(restored, [prepared], () => Store(state, [prepared], new(restored, new Dictionary<string, string>())));
					});
					return;
				}
			}
			owner.Output.Write(prepared, () => {
				// Failure reports must still reach the user after the archive stops accepting writes.
				if (prepared.Type == "transcript-reset") return;
				if (!owner._storageFailed) {
					OnSave(state, [prepared]);
				} else if (!state.Failed && prepared.Type is not ("side-conversation-closed" or "side-conversation-failed")) {
					throw StorageUnavailable();
				}
			});
		}

		protected override void OnCommitBlock(AcpConversationState state, AgentBlock block, IReadOnlyDictionary<string, string> sources, IReadOnlyList<AgentPaneMessage> rows) {
			AgentPaneMessage[] prepared = [.. rows.Select(Prepare).OfType<AgentPaneMessage>()];
			if (prepared.Length != rows.Count) return;
			var blockState = new AgentBlockState(runtime.Definition.Id, conversationId, block);
			owner.Output.WriteBlock(blockState, prepared, () => {
				if (owner._storageFailed) throw StorageUnavailable();
				Archive(() => Store(state, prepared, new(blockState, sources)));
			});
		}

		private static AcpSessionStoreException StorageUnavailable() => new(
			"The ACP conversation cannot continue until storage is available.", new IOException("Conversation storage failed."));

		protected override void OnSave(AcpConversationState state, IReadOnlyList<AgentPaneMessage> messages) =>
			Archive(() => Store(state, messages, null));

		private void Archive(Action write) {
			try {
				write();
			} catch (AcpSessionStoreException error) {
				owner.ArchiveFailed(error);
				throw;
			}
		}

		protected override void OnRestartProcess(AcpConversation conversation) => owner.Restart(clearSubmissions: false);

		protected override void OnBackgroundChanged() => runtime.UpdateBackground();

		protected override AcpConversation OnCreateSubagent(AcpConversationSpec spec, AgentConversationBinding binding) =>
			runtime.Create(spec, new SubagentPort(owner, runtime, spec), binding);
	}

	private class PrimaryPort(AcpAgentSession owner) : OwnedPort(owner, owner._runtime, null) {
		protected override AgentEventFeedback OnObserve(AgentEvent value) => Owner._context.Events.Observe(value);

		protected override AgentPaneMessage? Prepare(AgentPaneMessage message) => message;

		protected override void Store(AcpConversationState state, IReadOnlyList<AgentPaneMessage> messages, AcpBlockWrite? block) =>
			Owner._sessions.Commit(Owner._definition.Id, Owner._context.Workspace, state, messages, block);

		protected override void OnControlsChanged() => Owner.ControlStateChanged?.Invoke(Owner.ControlState);

		// Only the primary conversation reads and writes the session's own controls.
		protected override AgentControlTargets OnControlDefaults() => Owner._context.Controls.Restore();

		protected override void OnControlsRestored(IReadOnlyList<AgentControlAxis> opened, IReadOnlyList<AgentControlAxis> live, IReadOnlyCollection<string> held) =>
			Owner._context.Controls.Restored(opened, live, held);

		protected override void OnRememberControl(string axis, IReadOnlyList<AgentControlAxis> live, IReadOnlyCollection<string> held) =>
			Owner._context.Controls.Picked(axis, live, held);

		protected override void OnForgetControl(string axis, string value) => Owner._context.Controls.Dropped(axis, value);

		protected override void OnUsageChanged(AgentUsageSnapshot snapshot) => Owner.UsageChanged?.Invoke(snapshot);

		protected override void OnQueueChanged(IReadOnlyList<AgentTurnSubmission> queue) => Owner.QueuedSubmissionsChanged?.Invoke(queue);

		protected override void OnSubmissionsDropped(IReadOnlyList<AgentTurnSubmission> dropped) => Owner.SubmissionsDropped?.Invoke(dropped);

		protected override void OnSettled(AcpConversationState state, bool terminal) { }

		protected override bool OnFail(Exception error) => Owner.FailProcess(error);
	}
}
