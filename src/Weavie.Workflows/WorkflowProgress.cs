namespace Weavie.Workflows;

/// <summary>Where a stage or task stands, for a run's progress.</summary>
public enum WorkflowProgressState {
	/// <summary>Not reached, or left unfinished by a jump or a cancel.</summary>
	Todo,

	/// <summary>Working, or its decision is being made.</summary>
	Current,

	/// <summary>Finished.</summary>
	Done,

	/// <summary>Its <c>if</c> said no.</summary>
	Skipped,

	/// <summary>Its decision waits for the user.</summary>
	NeedsYou,

	/// <summary>The run paused in it.</summary>
	Failed,
}

/// <summary>One stage with work, or one task list, of a run's workflow as written.</summary>
/// <param name="Stage">The stage's id.</param>
/// <param name="State">Where its latest visit stands.</param>
/// <param name="Outcome">The first line of its latest summary, or empty.</param>
/// <param name="Visit">Its latest visit's id, or 0 before it is reached.</param>
/// <param name="Tasks">A task list's tasks once its list is known; otherwise empty.</param>
public sealed record WorkflowStageProgress(
	string Stage, WorkflowProgressState State, string Outcome, int Visit, IReadOnlyList<WorkflowTaskProgress> Tasks);

/// <summary>One task of a task list.</summary>
/// <param name="Task">Its 1-based index.</param>
/// <param name="Item">Its item text.</param>
/// <param name="State">Where its latest visit stands.</param>
/// <param name="Outcome">The first line of its summary, or empty.</param>
/// <param name="Visit">Its latest visit's id, or 0 before it starts.</param>
public sealed record WorkflowTaskProgress(int Task, string Item, WorkflowProgressState State, string Outcome, int Visit);

/// <summary>A run's progress through its workflow as written, from its visit log.</summary>
public static class WorkflowProgress {
	/// <summary>
	/// One item per stage with work or task list of <paramref name="definition"/>, in written order with groups flattened,
	/// each as <paramref name="run"/>'s latest visit of it stands.
	/// </summary>
	public static IReadOnlyList<WorkflowStageProgress> Of(WorkflowDefinition definition, WorkflowRun run) {
		ArgumentNullException.ThrowIfNull(definition);
		ArgumentNullException.ThrowIfNull(run);
		return [.. Items(definition.Stages, run, null)];
	}

	// A group's stages stand in for it; when its if skipped it, so are those of them not visited since.
	private static IEnumerable<WorkflowStageProgress> Items(IReadOnlyList<WorkflowStage> stages, WorkflowRun run, WorkflowVisit? skipped) =>
		stages.SelectMany(stage => {
			if (stage.Repeats || stage.Stages.Count == 0) return [Item(stage, run, skipped)];
			var group = run.Visits.LastOrDefault(v => v.Stage == stage.Id && v.Kind == WorkflowVisitKind.Group);
			var items = Items(stage.Stages, run, group?.State == WorkflowVisitState.Skipped ? group : skipped).ToList();
			return group is { State: WorkflowVisitState.Deciding or WorkflowVisitState.Asking or WorkflowVisitState.Paused } ? Holding(items, group) : items;
		});

	// A group deciding its if or then stands on the stage it visited latest, or on its first before any.
	private static List<WorkflowStageProgress> Holding(List<WorkflowStageProgress> items, WorkflowVisit group) {
		var latest = items.MaxBy(item => item.Visit)!;
		int at = latest.Visit > group.Id ? items.IndexOf(latest) : 0;
		items[at] = items[at] with { State = State(group), Visit = Math.Max(items[at].Visit, group.Id) };
		return items;
	}

	private static WorkflowStageProgress Item(WorkflowStage stage, WorkflowRun run, WorkflowVisit? skipped) {
		var visit = run.Visits.LastOrDefault(v => v.Stage == stage.Id && v.Kind is WorkflowVisitKind.Work or WorkflowVisitKind.List);
		if (skipped is not null && (visit is null || visit.Id < skipped.Id)) return new(stage.Id, WorkflowProgressState.Skipped, "", skipped.Id, []);
		if (visit is null) return new(stage.Id, WorkflowProgressState.Todo, "", 0, []);
		var tasks = visit.Kind == WorkflowVisitKind.List ? Tasks(stage, visit, run) : [];
		return new(stage.Id, State(visit), FirstLine(Outcome(run, visit)), visit.Id, tasks);
	}

	/// <summary>
	/// What <paramref name="visit"/> came to: its summary, or for a group or task list, which keeps none, its latest child's
	/// outcome that says anything.
	/// </summary>
	public static string Outcome(WorkflowRun run, WorkflowVisit visit) {
		ArgumentNullException.ThrowIfNull(run);
		ArgumentNullException.ThrowIfNull(visit);
		return visit.Summary.Length > 0 || visit.Kind is WorkflowVisitKind.Work or WorkflowVisitKind.Task
			? visit.Summary
			: run.Visits.Where(v => v.Parent == visit.Id).Reverse().Select(v => Outcome(run, v)).FirstOrDefault(text => text.Length > 0) ?? "";
	}

	// Every item of the list while it runs, then the tasks it made.
	private static IReadOnlyList<WorkflowTaskProgress> Tasks(WorkflowStage stage, WorkflowVisit list, WorkflowRun run) {
		var visits = run.Visits.Where(v => v.Parent == list.Id && v.Kind == WorkflowVisitKind.Task).ToList();
		var items = run.Frames.Select(frame => frame.Loops.GetValueOrDefault(stage.Id)).OfType<WorkflowLoop>().FirstOrDefault()?.Items
			?? [.. visits.DistinctBy(v => v.Task).Select(v => v.Item)];
		return [.. items.Select((item, i) => visits.LastOrDefault(v => v.Task == i + 1) is { } task
			? new WorkflowTaskProgress(i + 1, item, State(task), FirstLine(task.Summary), task.Id)
			: new WorkflowTaskProgress(i + 1, item, WorkflowProgressState.Todo, "", 0))];
	}

	private static WorkflowProgressState State(WorkflowVisit visit) => visit.State switch {
		WorkflowVisitState.Deciding or WorkflowVisitState.Running => WorkflowProgressState.Current,
		WorkflowVisitState.Asking => WorkflowProgressState.NeedsYou,
		WorkflowVisitState.Paused => WorkflowProgressState.Failed,
		WorkflowVisitState.Done => WorkflowProgressState.Done,
		WorkflowVisitState.Skipped => WorkflowProgressState.Skipped,
		_ => WorkflowProgressState.Todo,
	};

	private static string FirstLine(string text) => text.Split('\n', 2)[0].Trim();
}
