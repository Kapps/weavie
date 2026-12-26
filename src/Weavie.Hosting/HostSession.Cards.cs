using Weavie.Core.Agents;
using Weavie.Core.Editor;

namespace Weavie.Hosting;

public sealed partial class HostSession {
	/// <summary>
	/// Opens a card of the agent pane as a tab: a nested conversation by its id, or a dashboard, block or walkthrough by
	/// <paramref name="id"/> within its conversation. False when the session holds no such card.
	/// </summary>
	internal bool OpenAgentCard(string kind, string? conversationId, string? id, EditorOpenIntent intent) {
		var conversation = new ConversationView(Agent.Output, _agentProviderId, conversationId);
		// The page's cardTabPath builds the same paths.
		string? path = kind switch {
			"subagent" or "aside" when conversationId is not null && conversation.Rows.Count > 0 => $"{kind}:{conversationId}",
			AgentDashboards.ItemType when id is not null && conversation.Dashboard(id) is not null => AgentDashboards.TabPath(conversationId, id),
			"block" or "walkthrough" when id is not null && conversation.Block(id) is { Finding: null } => $"{kind}:{id}@{conversationId}",
			_ => null,
		};
		if (path is null) return false;
		OpenEditorOverlay(path, kind, intent);
		return true;
	}
}
