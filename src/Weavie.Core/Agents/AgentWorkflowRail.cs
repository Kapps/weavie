using Weavie.Workflows;

namespace Weavie.Core.Agents;

/// <summary>The rows a workflow run keeps in the session's conversation: one for the run, one per visit, one per question a running turn asks.</summary>
public static class AgentWorkflowRail {
	/// <summary>The run's title row type.</summary>
	public const string RunRow = "workflow-run";

	/// <summary>A visit's row type.</summary>
	public const string VisitRow = "workflow-visit";

	/// <summary>
	/// The row that marks where a running turn starts asking a question, carrying the origin a question's own turn carries.
	/// </summary>
	public const string QuestionRow = "workflow-question";

	/// <summary>The row that marks where a finished run ended, carrying its title.</summary>
	public const string RunEndRow = "workflow-run-end";

	/// <summary>The category a stage's own conversation's start row carries.</summary>
	public const string ConversationCategory = "workflow";

	/// <summary>
	/// Publishes each of <paramref name="run"/>'s rows that differs from the one <paramref name="conversation"/>, the session's
	/// own, holds under its item id; on load nothing has changed, so nothing is published.
	/// </summary>
	public static void Record(ConversationView conversation, string providerId, WorkflowRun run, Action<AgentPaneMessage> publish) {
		ArgumentNullException.ThrowIfNull(conversation);
		ArgumentNullException.ThrowIfNull(publish);
		var held = conversation.Rows
			.Where(message => message.Type is RunRow or VisitRow or QuestionRow or RunEndRow)
			.ToDictionary(message => message.ItemId!, StringComparer.Ordinal);
		foreach (var row in Rows(run, providerId)) {
			if (!Same(row, held.GetValueOrDefault(row.ItemId!))) publish(row);
		}
	}

	private static bool Same(AgentPaneMessage row, AgentPaneMessage? other) =>
		other is not null && (row.Run is { } run ? run.Same(other.Run) : row.Visit == other.Visit);

	/// <summary>
	/// <paramref name="run"/>'s rows for provider <paramref name="providerId"/>: its title, then its visits in the order each
	/// started, the question the running turn asks, and its end once it finished; none for a run that keeps no visits.
	/// </summary>
	internal static IReadOnlyList<AgentPaneMessage> Rows(WorkflowRun run, string providerId) {
		ArgumentNullException.ThrowIfNull(run);
		if (run.Visits.Count == 0) return [];
		var title = new AgentWorkflowRunRow(
			run.Id,
			run.WorkflowId,
			run.Phase switch {
				WorkflowPhase.Asking => "needsYou",
				WorkflowPhase.Paused => "paused",
				WorkflowPhase.Done => "done",
				WorkflowPhase.Cancelled => "cancelled",
				_ => "running",
			},
			run.Visits[0].Started.ToUnixTimeMilliseconds(),
			run.IsFinished ? run.Visits.Max(visit => visit.Ended ?? visit.Started).ToUnixTimeMilliseconds() : null,
			run.Prompt.OpensSession ? run.Prompt.Text : "",
			run.Prompt.OpensSession ? [.. run.Prompt.Images.Select(image => Path.Combine(run.DocumentsDirectory, image.File))] : []);
		return [
			new AgentPaneMessage { Type = RunRow, ProviderId = providerId, ItemId = $"run:{run.Id}", Run = title },
			.. run.Visits.Select(visit => new AgentPaneMessage {
				Type = VisitRow,
				ProviderId = providerId,
				ItemId = $"visit:{run.Id}/{visit.Id}",
				Visit = new AgentWorkflowVisitRow(
					run.Id, visit.Id, visit.Parent, visit.Stage, Camel(visit.Kind.ToString()), visit.Task, visit.Item, visit.Pass,
					Camel(visit.State.ToString()), WorkflowProgress.Outcome(run, visit), visit.Reason, visit.Role, visit.OwnConversation,
					visit.Started.ToUnixTimeMilliseconds(), visit.Ended?.ToUnixTimeMilliseconds(), visit.Attempts),
			}),
			.. run.Asked is { InReply: true } asked
				? run.Visits.Where(visit => visit.State == WorkflowVisitState.Asking).Select(visit => new AgentPaneMessage {
					Type = QuestionRow,
					ProviderId = providerId,
					ItemId = $"question:{run.Id}/{asked.Id}",
					Origin = new AgentTurnOrigin.Workflow(run.Id, visit.Id, "question"),
				})
				: [],
			.. run.IsFinished
				? [new AgentPaneMessage { Type = RunEndRow, ProviderId = providerId, ItemId = $"run:{run.Id}:end", Run = title }]
				: Array.Empty<AgentPaneMessage>(),
		];
	}

	private static string Camel(string name) => System.Text.Json.JsonNamingPolicy.CamelCase.ConvertName(name);
}
