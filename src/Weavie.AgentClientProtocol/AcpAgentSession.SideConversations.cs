using System.Globalization;
using Weavie.Core.Agents;
using Weavie.Core.Sessions;

namespace Weavie.AgentClientProtocol;

public sealed partial class AcpAgentSession {
	/// <inheritdoc/>
	public IReadOnlyList<AgentAside> Asides {
		get {
			lock (_turnTransitionGate) {
				bool canRestore = _primary.Ready && Restorable;
				return [.. _sideConversations.Values.Where(side => side.Owner is null && (_sides.ContainsKey(side.ConversationId) || (canRestore && Continuable(side))))
					.Select(side => new AgentAside(side.ConversationId, side.InitialPrompt, _sides.GetValueOrDefault(side.ConversationId) is { Settled: false }, AsideLabel(side)))];
			}
		}
	}

	/// <inheritdoc/>
	public void AskAside(bool fork, AgentTurnSubmission submission) {
		ArgumentNullException.ThrowIfNull(submission);
		if (submission.Text.Trim().Length == 0 && submission.Attachments.Count == 0) {
			throw new ArgumentException("Write a side question or attach an image.", nameof(submission));
		}
		lock (_turnTransitionGate) {
			EnsureConversationAdmission();
			var primary = _primary;
			if (!primary.Ready) throw new InvalidOperationException("Wait for the agent to be ready.");
			if (fork) EnsureForkSupport();
			if (submission.ReviewConceptId is { } concept && _sides.Values.Any(side =>
				!side.Settled && side.View.Rows.Any(row => row.Type == "side-conversation-started" && row.ReviewConceptId == concept))) {
				throw new InvalidOperationException("A walkthrough is already being generated for this concept.");
			}
			if (submission.Anchor is { } anchor) {
				// A side question is anchored only in a walkthrough; a file's lines are asked of the conversation itself.
				if (anchor.BlockId is not { } blockId) throw new ArgumentException("A side question's anchor names a walkthrough.", nameof(submission));
				if (Output.View(_definition.Id, anchor.ConversationId).Block(blockId)?.Walkthrough is null) {
					throw new InvalidOperationException("That walkthrough is no longer shown.");
				}
			}
			var spec = ChildSpec(primary, primary, fork, submission.Text, AcpConversationRole.Side);
			StartOwned(spec with { Seed = spec.Seed with { Pending = [primary.Normalize(submission)!] } }, _context.Bindings.Side(spec.Seed.Continuation.ConversationId));
		}
	}

	/// <inheritdoc/>
	public void ReplyAside(string conversationId, AgentTurnSubmission submission) {
		ArgumentException.ThrowIfNullOrEmpty(conversationId);
		ArgumentNullException.ThrowIfNull(submission);
		if (submission.Text.Trim().Length == 0 && submission.Attachments.Count == 0) {
			throw new ArgumentException("Write a side reply or attach an image.", nameof(submission));
		}
		lock (_turnTransitionGate) {
			EnsureConversationAdmission();
			if (NestedConversation(conversationId) is { OwnsWork: true } conversation) {
				if (!conversation.Live) throw new InvalidOperationException("That conversation has ended.");
				conversation.Submit(submission);
				return;
			}
			if (_sideConversations.GetValueOrDefault(conversationId) is not { Owner: null } state || !Continuable(state)) {
				throw new InvalidOperationException("That side conversation is no longer available.");
			}
			if (!_primary.Ready) throw new InvalidOperationException("Wait for the agent to be ready.");
			if (!Restorable) throw new InvalidOperationException($"{_definition.Name} cannot restore this side conversation.");
			var seed = AcpConversationHandoff.Fresh(state) with { Pending = [submission] };
			StartOwned(new(seed, AcpConversationOpening.Continue, AcpConversationRole.Side), _context.Bindings.Side(conversationId));
		}
	}

	private const string WalkthroughCategory = "walkthrough";

	/// <inheritdoc/>
	public void RetryWalkthrough(string conversationId) {
		ArgumentException.ThrowIfNullOrEmpty(conversationId);
		lock (_turnTransitionGate) {
			EnsureConversationAdmission();
			if (!_primary.Ready) throw new InvalidOperationException("Wait for the agent to be ready.");
			var view = Output.View(_definition.Id, conversationId);
			var rows = view.Rows;
			if (rows.FirstOrDefault(row => row.Type == "side-conversation-started") is not { Category: WalkthroughCategory, Text: { } ask, Summary: { } topic } marker)
				throw new InvalidOperationException("That card is not a walkthrough request.");
			if (rows.Any(row => AgentBlockReferences.IsBlockRow(row) && view.Block(row.BlockId!)?.Walkthrough is not null))
				throw new InvalidOperationException("That walkthrough is already published.");
			if (_sides.TryGetValue(conversationId, out var previous)) {
				if (previous.Conversation.HasWork) return;
				_sides.Remove(conversationId);
				previous.Conversation.Retire();
				DisposeSide(previous);
			}
			var kept = _sideConversations.GetValueOrDefault(conversationId);
			var state = NewContinuation(conversationId, long.Parse(marker.AnchorTurnId!, CultureInfo.InvariantCulture), ask, guidanceSent: false)
				with { FreshAside = true, TurnNumber = kept?.TurnNumber ?? 0 };
			var seed = AcpConversationHandoff.Fresh(state) with { Pending = [AgentTurnSubmission.Prompt(ask) with { WalkthroughTopic = topic, ReviewConceptId = marker.ReviewConceptId }] };
			StartOwned(new(seed, AcpConversationOpening.Continue, AcpConversationRole.Side), _context.Bindings.Side(conversationId));
		}
	}

	/// <inheritdoc/>
	public void StopAside(string conversationId) {
		ArgumentException.ThrowIfNullOrEmpty(conversationId);
		lock (_turnTransitionGate) {
			// Any nested card's conversation: a side question, or one a workflow owns.
			if (NestedConversation(conversationId) is not { Live: true, HasWork: true } conversation) return;
			if (!conversation.Ready && Output.View(_definition.Id, conversationId).Rows.Any(row => row is { Type: "side-conversation-started", Category: WalkthroughCategory })
				&& _sides.Remove(conversationId, out var opening)) {
				Suspend(conversation, "Side conversation stopped.");
				_primary.Publish(SideMessage(Side(conversation.Continuation), "side-conversation-closed", "cancelled"));
				DisposeSide(opening);
			} else conversation.Interrupt();
		}
	}

	/// <inheritdoc/>
	public void SetCardCollapsed(AgentCardRef card, bool collapsed) {
		ArgumentNullException.ThrowIfNull(card);
		lock (_turnTransitionGate) {
			ObjectDisposedException.ThrowIf(_disposed, this);
			var view = Output.View(_definition.Id, card.ConversationId);
			var marker = (card.DashboardId is { } dashboard ? view.Dashboard(dashboard)
				: card.BlockId is { } block ? view.Rows.FirstOrDefault(message => AgentBlockReferences.IsBlockRow(message) && message.BlockId == block)
				: card.ConversationId is null ? null : view.Rows.FirstOrDefault(message => message.Type == "side-conversation-started"))
				?? throw new InvalidOperationException("That card is no longer in this conversation.");
			// Its own row type, never the card's row again: a re-emitted item row would join the publishing turn's items.
			_primary.Publish(marker with {
				Type = card.DashboardId is not null ? AgentDashboards.Collapsed : card.BlockId is not null ? "block-collapsed" : "side-conversation-collapsed",
				Text = null,
				Summary = null,
				Status = collapsed ? "collapsed" : "expanded",
			});
		}
	}

	/// <inheritdoc/>
	public void SetReplyCard(string submissionId, AgentReplyCardState state) {
		ArgumentException.ThrowIfNullOrEmpty(submissionId);
		lock (_turnTransitionGate) {
			ObjectDisposedException.ThrowIf(_disposed, this);
			// Its prompt may still be queued, so the row stands alone and the pane applies it wherever the prompt lands.
			_primary.Publish(new AgentPaneMessage {
				Type = "reply-card",
				ProviderId = _definition.Id,
				ItemId = submissionId,
				Status = state switch {
					AgentReplyCardState.Collapsed => "collapsed",
					AgentReplyCardState.Dismissed => "dismissed",
					_ => "expanded",
				},
			});
		}
	}

	/// <inheritdoc/>
	public void RecordWorkflow(Weavie.Workflows.WorkflowRun run) {
		ArgumentNullException.ThrowIfNull(run);
		lock (_turnTransitionGate) {
			ObjectDisposedException.ThrowIf(_disposed, this);
			// Each row stands outside any turn, like a card's state row, so it never joins the turn being published.
			AgentWorkflowRail.Record(Output.View(_definition.Id, null), _definition.Id, run, _primary.Publish);
		}
	}

	private void EnsureForkSupport() {
		if (!Forkable) {
			throw new InvalidOperationException(
				$"{_definition.Name} does not support context-preserving side conversations.");
		}
	}

	private void CloseUnrestorableAsides() {
		if (Restorable) return;
		foreach (var state in _sideConversations.Values.Where(side => side.Owner is null && Continuable(side) && !_sides.ContainsKey(side.ConversationId)).ToArray()) {
			ForgetKept(state);
		}
	}

	private void CompleteSideTurn(string conversationId) {
		AcpConversationHandle? runtime;
		lock (_turnTransitionGate) {
			if (!_sides.Remove(conversationId, out runtime)) return;
			runtime.Conversation.Retire();
			PublishSideTerminal(Side(runtime.Conversation.Continuation));
		}
		DisposeSide(runtime);
	}

	private void SuspendSides(string reason) {
		foreach (var side in Sides()) {
			lock (_turnTransitionGate) _sides.Remove(side.Id);
			Suspend(side.Conversation, reason);
			if (side.Conversation.ThreadId is null) PublishSideTerminal(Side(side.Conversation.Continuation));
			DisposeSide(side);
		}
	}

	// Ends the incarnation with its continuation saved, so a later one restores it on a new process.
	private static void Suspend(AcpConversation conversation, string reason) {
		conversation.TerminalizeForRestart(clearSubmissions: true, reason);
		conversation.Save([]);
		conversation.SettleInteractions();
		conversation.Retire();
	}

	private void SuspendIndependent(string reason) {
		foreach (var conversation in _runtime.Conversations.Where(conversation => conversation.Independent)) Suspend(conversation, reason);
	}

	private void DisposeSide(AcpConversationHandle runtime) {
		_context.Events.Observe(new AgentConversationRemoved(runtime.Id));
		QueueBackground();
		_ = runtime.DisposeAsync();
	}

	private void PublishSideTerminal(SideConversation side) => _primary.Publish(SideTerminal(side));

	private AgentPaneMessage SideMarker(SideConversation side, string status) =>
		SideMessage(side, "side-conversation-started", status) with { Text = side.InitialPrompt };

	private AgentPaneMessage SideTerminal(SideConversation side) => SideMessage(side, "side-conversation-failed", "failed");

	private AgentPaneMessage SideMessage(SideConversation side, string type, string status) => new() {
		Type = type,
		ProviderId = _definition.Id,
		ThreadId = _primary.ThreadId,
		ConversationId = side.ConversationId,
		AnchorTurnId = side.AnchorTurnNumber.ToString(CultureInfo.InvariantCulture),
		IsPrimaryThread = false,
		Status = status,
	};

	private static string AsideLabel(AcpConversationState state) => state.FreshAside ? "Aside" : "BTW";

	private static bool Continuable(AcpConversationState side) => side is { Failed: false, SessionId: not null };

	private static SideConversation Side(AcpConversationState state) =>
		new(state.ConversationId, state.AnchorTurnNumber, state.InitialPrompt);

	private sealed record SideConversation(string ConversationId, long AnchorTurnNumber, string InitialPrompt);

}
