namespace Weavie.Workflows;

// The run's visit log. A stage's visit opens when it is entered (its if, if any, decides inside it) and closes when the
// stage is done, or when its then decision has been answered; one led back to a stage opens that stage's next pass.
internal sealed partial class WorkflowTransitions {
	private static WorkflowVisitKind Kind(WorkflowStage stage) =>
		stage.Repeats ? WorkflowVisitKind.List : stage.Stages.Count > 0 ? WorkflowVisitKind.Group : WorkflowVisitKind.Work;

	private static bool IsOpen(WorkflowVisit visit) =>
		visit.State is WorkflowVisitState.Deciding or WorkflowVisitState.Running or WorkflowVisitState.Asking or WorkflowVisitState.Paused;

	// The open visit of stage as kind, or null.
	private static WorkflowVisit? Find(WorkflowRun run, string stage, WorkflowVisitKind kind) =>
		run.Visits.LastOrDefault(visit => visit.Stage == stage && visit.Kind == kind && IsOpen(visit));

	// The open visit doing stage's work: its own, or its task's; 0 for a run with no visit log.
	internal static int Leaf(WorkflowRun run, string stage) =>
		run.Visits.LastOrDefault(visit => visit.Stage == stage && IsOpen(visit) && visit.Kind is WorkflowVisitKind.Work or WorkflowVisitKind.Task)?.Id ?? 0;

	// The visit of the group or task that record frame is the body of; 0 for the root, or for a run that began before
	// runs kept visits and so has none.
	private static int Holder(WorkflowRun run, WorkflowFrame frame) =>
		frame.Parent.Length == 0 ? 0
		: run.Visits.LastOrDefault(visit => visit.Stage == frame.Stage && IsOpen(visit) && (frame.Entry > 0
			? visit.Kind == WorkflowVisitKind.Task && visit.Task == frame.Entry
			: visit.Kind == WorkflowVisitKind.Group))?.Id ?? 0;

	// Stage, sitting in record frame, visited as its own kind in state; an open visit of it (its if's) carries on instead.
	private WorkflowRun Visit(WorkflowRun run, WorkflowFrame frame, WorkflowStage stage, WorkflowVisitState state) =>
		Find(run, stage.Id, Kind(stage)) is { } open
			? Change(run, open.Id, visit => visit with { State = state })
			: Append(run, Holder(run, frame), stage, Kind(stage), 0, "", state,
				stage.Run is not null && !stage.Repeats && TurnConversation(frame, stage) is not null);

	// Entry number entry of repeated stage, whose record is frame, under its list's visit.
	private WorkflowRun VisitTask(WorkflowRun run, WorkflowFrame frame, WorkflowStage stage) =>
		Append(run, Find(run, stage.Id, WorkflowVisitKind.List)?.Id ?? 0, stage, WorkflowVisitKind.Task, frame.Entry, frame.Item,
			WorkflowVisitState.Running, stage.Stages.Count == 0 && TurnConversation(frame, stage) is not null);

	private WorkflowRun Append(
		WorkflowRun run, int parent, WorkflowStage stage, WorkflowVisitKind kind, int task, string item, WorkflowVisitState state,
		bool ownConversation) => run with {
			Visits = [.. run.Visits, new WorkflowVisit {
				Id = run.Visits.Count + 1,
				Parent = parent,
				Stage = stage.Id,
				Kind = kind,
				Task = task,
				Item = item,
				Pass = run.Visits.Count(visit => visit.Parent == parent && visit.Stage == stage.Id && visit.Kind == kind && visit.Task == task) + 1,
				State = state,
				Summary = "",
				Reason = "",
				Role = stage.Role,
				Context = stage.Context,
				OwnConversation = ownConversation,
				Started = environment.Time.GetUtcNow(),
				Ended = null,
				Attempts = 0,
			}],
		};

	// The current stage's working visit (its own, or its entry's) given the agent's summary; it ends unless a then decision follows.
	private WorkflowRun Completed(WorkflowRun run, WorkflowStage stage, bool entry, string summary) {
		var kind = entry ? WorkflowVisitKind.Task : WorkflowVisitKind.Work;
		if (Find(run, stage.Id, kind) is { } open) {
			run = Change(run, open.Id, visit => visit with { Summary = summary, Ended = environment.Time.GetUtcNow() });
		}
		return entry ? run : Settle(run, stage);
	}

	// Stage's visit, whose then decision led back to it, works again.
	private static WorkflowRun Reopen(WorkflowRun run, WorkflowStage stage) =>
		Find(run, stage.Id, WorkflowVisitKind.Work) is { } open
			? Change(run, open.Id, visit => visit with { State = WorkflowVisitState.Running, Ended = null })
			: run;

	// Stage's visit as its own kind ends as done, unless its then decision is still to be answered.
	private WorkflowRun Settle(WorkflowRun run, WorkflowStage stage) =>
		stage.Then is WorkflowThen.Decide ? run : Close(run, stage, Kind(stage), WorkflowVisitState.Done);

	private WorkflowRun Close(WorkflowRun run, WorkflowStage stage, WorkflowVisitKind kind, WorkflowVisitState state) =>
		Find(run, stage.Id, kind) is { } open
			? Change(run, open.Id, visit => visit with { State = state, Ended = visit.Ended ?? environment.Time.GetUtcNow() })
			: run;

	// Stage's open visit, with who answered its decision and how.
	private WorkflowRun Decided(WorkflowRun run, WorkflowStage stage, string reason) =>
		Find(run, stage.Id, Kind(stage)) is { } open ? Change(run, open.Id, visit => visit with { Reason = reason }) : run;

	// A stage its if said no to, with who said so.
	private WorkflowRun Skipped(WorkflowRun run, WorkflowStage stage, string reason) =>
		Find(run, stage.Id, Kind(stage)) is { } open ? Change(Close(run, stage, Kind(stage), WorkflowVisitState.Skipped), open.Id,
			visit => visit with { Reason = reason }) : run;

	// The visit whose decision is in flight takes state.
	private WorkflowRun Deciding(WorkflowRun run, WorkflowVisitState state) =>
		Find(run, run.Stage, Kind(definition.Stage(run.Stage))) is { } open ? Change(run, open.Id, visit => visit with { State = state }) : run;

	// The current stage's innermost open visit, paused with reason.
	private static WorkflowRun Paused(WorkflowRun run, string reason) => Innermost(run, visit => visit with { State = WorkflowVisitState.Paused, Reason = reason });

	// A rejected completion counts against the current stage's innermost open visit.
	private static WorkflowRun Rejected(WorkflowRun run) => Innermost(run, visit => visit with { Attempts = visit.Attempts + 1 });

	private static WorkflowRun Innermost(WorkflowRun run, Func<WorkflowVisit, WorkflowVisit> change) =>
		run.Visits.LastOrDefault(visit => visit.Stage == run.Stage && IsOpen(visit)) is { } open ? Change(run, open.Id, change) : run;

	// The paused visit works again; a decision it was waiting on sets its own state when it is asked again.
	private static WorkflowRun Unpaused(WorkflowRun run) => run with {
		Visits = [.. run.Visits.Select(visit => visit.State == WorkflowVisitState.Paused
			? visit with { State = WorkflowVisitState.Running, Reason = "" } : visit)],
	};

	// The user jumped away from stage: its open visit and every visit inside it are left.
	private WorkflowRun Left(WorkflowRun run, WorkflowStage stage) =>
		Find(run, stage.Id, Kind(stage)) is { } from ? End(run, from.Id, WorkflowVisitState.Left, environment.Time.GetUtcNow()) : run;

	// The run was cancelled at at: every open visit is.
	private static WorkflowRun Cancelled(WorkflowRun run, DateTimeOffset at) => End(run, 1, WorkflowVisitState.Cancelled, at);

	// Every open visit from id on (a visit and all it holds, as each later open one is inside it) ends in state.
	private static WorkflowRun End(WorkflowRun run, int id, WorkflowVisitState state, DateTimeOffset at) => run with {
		Visits = [.. run.Visits.Select(visit => visit.Id >= id && IsOpen(visit) ? visit with { State = state, Ended = visit.Ended ?? at } : visit)],
	};

	private static WorkflowRun Change(WorkflowRun run, int id, Func<WorkflowVisit, WorkflowVisit> change) =>
		run with { Visits = [.. run.Visits.Select(visit => visit.Id == id ? change(visit) : visit)] };
}
