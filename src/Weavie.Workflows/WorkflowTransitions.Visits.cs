namespace Weavie.Workflows;

// The run's visit log: a pass through a stage opens a visit, and the stage's completion closes it.
internal sealed partial class WorkflowTransitions {
	// A new visit of stage's work in record frame.
	private WorkflowRun Visit(WorkflowRun run, WorkflowFrame frame, WorkflowStage stage) => run with {
		Visits = [.. run.Visits, new WorkflowVisit {
			Id = run.Visits.Count + 1,
			Parent = 0,
			Stage = stage.Id,
			Kind = WorkflowVisitKind.Work,
			Task = 0,
			Item = "",
			Pass = run.Visits.Count(visit => visit.Parent == 0 && visit.Stage == stage.Id) + 1,
			State = WorkflowVisitState.Running,
			Summary = "",
			Reason = "",
			Role = stage.Role,
			Context = stage.Context,
			OwnConversation = TurnConversation(frame, stage) is not null,
			Started = environment.Time.GetUtcNow(),
			Ended = null,
			Attempts = 0,
		}],
	};

	// The open visit of the run's current stage, done with the agent's summary.
	private WorkflowRun Done(WorkflowRun run, string summary) =>
		Change(run, visit => visit with { State = WorkflowVisitState.Done, Summary = summary, Ended = environment.Time.GetUtcNow() });

	private static WorkflowRun Change(WorkflowRun run, Func<WorkflowVisit, WorkflowVisit> change) {
		int open = run.Visits.ToList().FindLastIndex(visit => visit.Stage == run.Stage && visit.Ended is null);
		return open < 0 ? run : run with { Visits = [.. run.Visits.Select((visit, i) => i == open ? change(visit) : visit)] };
	}
}
