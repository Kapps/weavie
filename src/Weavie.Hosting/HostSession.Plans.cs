using Weavie.Core.Editor;
using Weavie.Hosting.Agents;
using Weavie.Hosting.Messaging;

namespace Weavie.Hosting;

public sealed partial class HostSession {
	private readonly HashSet<string> _openedPlanReviews = new(StringComparer.Ordinal);

	/// <summary>Reveals the exact agent plan, or the plan file it reviews, and keeps a plan document current.</summary>
	public bool OpenAgentPlan(string providerId, string? conversationId, string threadId, string turnId, string itemId) =>
		Agent.WithCompletedPlan(providerId, conversationId, threadId, turnId, itemId, plan => {
			string path = AgentPlanProtocol.Path(plan);
			State.Set("editor", path, "agentPlan", WireJson.Default.AgentPlanShown, AgentPlanProtocol.Show(plan, path));
			OpenEditorOverlay(path, "plan", EditorOpenIntent.Navigation);
		})
		|| Agent.WithPlanFile(providerId, conversationId, threadId, turnId, itemId, path => PublishEditorFileOpen(path, default, preview: false, rendered: false, scratch: false, EditorOpenIntent.Navigation));

	/// <summary>Reveals the newest plan the main conversation completed or asked to have reviewed; false when there is none.</summary>
	internal bool OpenNewestAgentPlan() =>
		Agent.NewestPlan(_agentProviderId) is { } plan
		&& OpenAgentPlan(plan.ProviderId, plan.ConversationId, plan.ThreadId!, plan.TurnId!, plan.ItemId!);

	private void UpdateAgentPlans(AgentPlansSnapshot plans, bool autoOpen) {
		var documents = plans.Documents.ToDictionary(AgentPlanProtocol.Path, StringComparer.Ordinal);
		foreach (var tab in EditorSession.Open.Where(tab => tab.Kind == "plan")) {
			if (documents.TryGetValue(tab.Path, out var plan)) {
				State.Set("editor", tab.Path, "agentPlan", WireJson.Default.AgentPlanShown, AgentPlanProtocol.Show(plan, tab.Path));
			} else {
				State.Set("editor", tab.Path, "agentPlanRemoved", WireJson.Default.AgentPlanRemoved, new(tab.Path));
			}
		}
		State.Set("planReview", "reviews", "reviews", WireJson.Default.AgentPlanReviewsWire, new(plans.Reviews));
		_openedPlanReviews.IntersectWith(plans.Reviews.Select(review => review.RequestId));
		if (!autoOpen) return;
		foreach (var review in plans.Reviews) {
			if (_openedPlanReviews.Add(review.RequestId)) {
				PublishEditorFileOpen(review.Path, default, preview: false, rendered: false, scratch: false, EditorOpenIntent.Background);
			}
		}
	}
}
