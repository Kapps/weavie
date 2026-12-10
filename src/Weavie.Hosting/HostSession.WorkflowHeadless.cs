using Weavie.Core.Agents;
using Weavie.Core.Workflows;
using Weavie.Workflows;

namespace Weavie.Hosting;

public sealed partial class HostSession {

	// Opens a stage's conversation on another provider's agent, continuing by the id the run keeps for it.
	private sealed class HeadlessStageConversations(HostSession session, WorkflowStageConversation description) : IStructuredAgentConversations {
		public async Task<IAgentConversation> OpenFreshAsync(AgentConversationBinding binding, CancellationToken ct) {
			var conversation = await OpenAsync(binding, null, ct).ConfigureAwait(false);
			session.Workflow.KeepConversationSession(description.Key, conversation.SessionId);
			return conversation;
		}

		public Task<IAgentConversation> OpenForkAsync(AgentConversationBinding binding, CancellationToken ct) =>
			throw new WorkflowException("A stage on another provider's agent can't fork a conversation.");

		public async Task<IAgentConversation?> RestoreAsync(AgentConversationBinding binding, CancellationToken ct) {
			if (session.Workflow.ConversationSession(description.Key) is { } kept) return await OpenAsync(binding, kept, ct).ConfigureAwait(false);
			await binding.Tools.DisposeAsync().ConfigureAwait(false);
			return null;
		}

		// The run's record keeps the id, so there is nothing kept here to forget.
		public void Forget(Func<AgentConversationKey, bool> owners) {
		}

		private async Task<IHeadlessAgentConversation> OpenAsync(AgentConversationBinding binding, string? sessionId, CancellationToken ct) {
			try {
				return await session._consultation.OpenHeadlessAsync(description.Agent!.Provider, new AgentHeadlessOpening {
					Workspace = session.WorkspaceRoot,
					Binding = binding,
					Registry = session.Registry,
					Output = session.Agent.Output,
					Settings = session._settings,
					FileSystem = session._fileSystem,
					Events = session.Events,
					SessionId = sessionId,
				}, ct).ConfigureAwait(false);
			} catch {
				await binding.Tools.DisposeAsync().ConfigureAwait(false);
				throw;
			}
		}
	}
}
