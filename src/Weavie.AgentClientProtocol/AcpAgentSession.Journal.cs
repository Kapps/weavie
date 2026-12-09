using Weavie.Core.Agents;
using Weavie.Core.Sessions;

namespace Weavie.AgentClientProtocol;

public sealed partial class AcpAgentSession {
	private readonly Dictionary<string, AcpConversationState> _sideConversations = new(StringComparer.Ordinal);
	private volatile bool _storageFailed;
	private Task _archiveStop = Task.CompletedTask;
	private bool _displayRestored;
	private Exception? _restoreFailure;

	private void ArchiveFailed(AcpSessionStoreException error) {
		lock (_turnTransitionGate) {
			if (_storageFailed) return;
			_storageFailed = true;
			var owner = _primary;
			_archiveStop = Task.Run(() => {
				lock (_turnTransitionGate) if (owner.Live) _runtime.Fail(error);
			});
		}
	}

	/// <inheritdoc/>
	public void Restore() {
		try {
			var (messages, blocks) = RestoreDisplay();
			Output.Restore(messages, blocks);
		} catch (Exception error) {
			// Reported by Start, once the session's failure observers are wired.
			_restoreFailure = error;
		}
	}

	private (IReadOnlyList<AgentPaneMessage> Messages, IReadOnlyList<AgentBlockState> Blocks) RestoreDisplay() {
		lock (_turnTransitionGate) {
			try {
				var states = _sessions.ReadConversations(_definition.Id, _context.Workspace);
				var messages = _sessions.ReadMessages(_definition.Id, _context.Workspace);
				_sideConversations.Clear();
				foreach (var state in states) {
					if (state.ConversationId.Length == 0) _primary.RestoreContinuation(Untouched(state));
					else _sideConversations.Add(state.ConversationId, state);
				}
				_storageFailed = false;
				var recovery = AgentPaneRecovery.Interrupt(messages).ToList();
				var latestSideMarkers = messages.Where(message => message.Type is "side-conversation-started" or "side-conversation-closed" or "side-conversation-failed")
					.GroupBy(message => message.ConversationId!).ToDictionary(group => group.Key, group => group.Last(), StringComparer.Ordinal);
				recovery.AddRange(latestSideMarkers.Values.Where(message => message.Type == "side-conversation-started"
					&& !_sideConversations.ContainsKey(message.ConversationId!))
					.Select(message => message with { Type = "side-conversation-closed", Text = null, Summary = null, Status = "closed" }));
				if (recovery.Count > 0) _primary.Save(recovery);
				foreach (var state in _sideConversations.Values.ToArray()) {
					if ((!state.Failed && state.SessionId is not null) || latestSideMarkers.GetValueOrDefault(state.ConversationId)?.Type is "side-conversation-failed" or "side-conversation-closed") continue;
					var failed = state with { Failed = true };
					var terminal = SideTerminal(Side(state));
					_sessions.Save(_definition.Id, _context.Workspace, failed, [terminal]);
					_sideConversations[state.ConversationId] = failed;
					recovery.Add(terminal);
				}
				List<AgentPaneMessage> restored = [.. messages, .. recovery];
				var blocks = _sessions.ReadBlocks(_definition.Id, _context.Workspace, restored);
				_displayRestored = true;
				return (restored, blocks);
			} catch (AcpSessionStoreException) {
				_storageFailed = true;
				throw;
			}
		}
	}
}
