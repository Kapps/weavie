namespace Weavie.Workflows;

// The run's records: entering a stage with stages or a repeated stage opens one, finishing its list closes it.
internal sealed partial class WorkflowTransitions {
	// Starts a stage whose if (if any) said yes: a repetition, its stages, or its work.
	private WorkflowStep Begin(WorkflowRun run, WorkflowFrame frame, WorkflowStage stage) {
		frame = run.FrameOf(frame.Id)!;
		run = run with { Frame = frame.Id, Stage = stage.Id };
		if (stage.Context == WorkflowContext.Fork && stage.Reuse is null) {
			// A fork entered again copies its source again, and the earlier copy's undelivered reports go with it.
			run = Update(run, frame.Id, f => f with {
				Opened = [.. f.Opened.Where(o => o != stage.Id)],
				Prompted = [.. f.Prompted.Where(o => o != stage.Id)],
				Owed = Without(f.Owed, stage.Id),
			});
		}

		if (stage.Repeats) {
			run = Visit(run, frame, stage, WorkflowVisitState.Running);
			if (!TryResolve(run, stage.Foreach!, out var list, out string missing)) return Pause(run, missing);
			var items = list.Flat();
			// With nothing to repeat there is no then to ask, so the list's visit ends here whatever its then would decide.
			if (items.Count == 0) {
				run = Close(run, stage, WorkflowVisitKind.List, WorkflowVisitState.Done);
				return Enter(Store(run, frame, stage, Repeated(stage, [], [])), frame, Following(stage));
			}

			run = Update(run, frame.Id, f => f with { Loops = new(f.Loops) { [stage.Id] = new() { Items = items, Results = [] } } });
			return StartEntry(run, frame, stage, 1);
		}

		if (stage.Stages.Count > 0) {
			run = Visit(run, frame, stage, WorkflowVisitState.Running);
			if (Body(run, frame.Id, stage.Id) is not { } body) (run, body) = AddFrame(run, frame, stage, 0, "");
			return Enter(run, body, stage.Stages[0].Id);
		}

		run = Visit(run, frame, stage, WorkflowVisitState.Running);
		return stage.Continuation is null ? Open(run, frame, stage) : ContinueIn(run, frame, stage);
	}

	private WorkflowStep StartEntry(WorkflowRun run, WorkflowFrame parent, WorkflowStage stage, int entry) {
		parent = run.FrameOf(parent.Id)!;
		(run, var frame) = AddFrame(run, parent, stage, entry, parent.Loops[stage.Id].Items[entry - 1]);
		run = VisitTask(run, frame, stage);
		var step = stage.Stages.Count > 0 ? Enter(run, frame, stage.Stages[0].Id) : Open(run, frame, stage);
		return step with { Effects = [new WorkflowEffect.EnterStage(), .. step.Effects] };
	}

	// The record's list is done: the stage it is an instance of finishes with the outputs it copies.
	private WorkflowStep Finish(WorkflowRun run, WorkflowFrame frame) {
		frame = run.FrameOf(frame.Id)!;
		if (frame.Parent.Length == 0) {
			run = run with { Decision = null, Asked = null, PausedReason = null, Attempts = 0, Kickoff = null };
			string finished = $"Workflow {definition.Id} finished." + (run.Note.Length == 0 ? "" : $" User feedback: {run.Note}");
			if (definition.Summary is { } summary) return Send(run with { Phase = WorkflowPhase.Done, Note = "" },
				WorkflowKickoff.Prompt(Join(finished, summary.Render(reference => ResolveValue(run, reference))))
					with { Purpose = WorkflowKickoffPurpose.Summary });
			if (OwedTo(run, null).Length > 0) return Send(run with { Phase = WorkflowPhase.Done, Note = "" },
				WorkflowKickoff.Prompt(finished) with { Purpose = WorkflowKickoffPurpose.Notice });
			return new WorkflowStep(
				run with { Phase = WorkflowPhase.Done, Note = "", Kickoff = null },
				[new WorkflowEffect.Notify($"Workflow {definition.Id} finished."
					+ (run.Note.Length == 0 ? "" : $" Feedback with no stage left to receive it: {run.Note}"))]);
		}

		var stage = definition.Stage(frame.Stage);
		var values = new Dictionary<string, WorkflowValue>(StringComparer.Ordinal);
		foreach (var output in stage.Outputs) {
			if (frame.Outputs.GetValueOrDefault(output.Source!.Scope)?.GetValueOrDefault(output.Source.Name) is { } value) values[output.Name] = value;
		}

		var parent = run.FrameOf(frame.Parent)!;
		run = Report(run with { Frame = parent.Id, Stage = stage.Id }, stage, frame.Entry > 0 ? frame : null, parent, values, run.Summary);
		var step = frame.Entry > 0 ? EndEntry(run, frame, values) : Advance(Store(Settle(run, stage), parent, stage, values), parent, stage);
		return step with { Effects = [new WorkflowEffect.EnterStage(), .. step.Effects] };
	}

	// An entry finished: its record and everything in it go, and the next entry starts or the repetition finishes.
	private WorkflowStep EndEntry(WorkflowRun run, WorkflowFrame entry, Dictionary<string, WorkflowValue> values) {
		entry = run.FrameOf(entry.Id)!;
		var stage = definition.Stage(entry.Stage);
		var loop = run.FrameOf(entry.Parent)!.Loops[stage.Id];
		loop = loop with { Results = [.. loop.Results, values] };
		run = Discard(Close(run with { Frame = entry.Parent, Stage = stage.Id }, stage, WorkflowVisitKind.Task, WorkflowVisitState.Done), [entry.Id]);
		if (entry.Entry < loop.Items.Count) {
			run = Update(run, entry.Parent, f => f with { Loops = new(f.Loops) { [stage.Id] = loop } });
			return StartEntry(run, run.FrameOf(entry.Parent)!, stage, entry.Entry + 1);
		}

		run = Update(run, entry.Parent, f => f with { Loops = Without(f.Loops, stage.Id) });
		run = Store(Settle(run, stage), run.FrameOf(entry.Parent)!, stage, Repeated(stage, loop.Items, loop.Results));
		var step = Advance(run, run.FrameOf(entry.Parent)!, stage);
		return step with { Effects = [new WorkflowEffect.EnterStage(), .. step.Effects] };
	}

	// A repeated stage's outputs: each holds the value of every entry that reported it, none when no entry did.
	private static Dictionary<string, WorkflowValue> Repeated(
		WorkflowStage stage, IReadOnlyList<string> items, IReadOnlyList<Dictionary<string, WorkflowValue>> results) =>
		stage.Outputs.ToDictionary(output => output.Name, output => new WorkflowValue {
			Entries = [.. results.Select((result, i) => (result, i)).Where(r => r.result.ContainsKey(output.Name))
				.Select(r => new WorkflowEntryValue { Item = items[r.i], Value = r.result[output.Name] })],
		}, StringComparer.Ordinal);

	/// <summary>The record of non-repeated stage <paramref name="stage"/> with stages, inside record <paramref name="frame"/>, once entered.</summary>
	internal static WorkflowFrame? Body(WorkflowRun run, string frame, string stage) =>
		run.Frames.FirstOrDefault(f => f.Parent == frame && f.Stage == stage && f.Entry == 0);

	private static WorkflowRun Store(WorkflowRun run, WorkflowFrame frame, WorkflowStage stage, Dictionary<string, WorkflowValue> values) =>
		Update(run, frame.Id, f => f with { Outputs = new(f.Outputs) { [stage.Id] = values } });

	// A stage that ran in its own conversation reports to the one it sits in.
	private static WorkflowRun Report(
		WorkflowRun run, WorkflowStage stage, WorkflowFrame? entry, WorkflowFrame sits, Dictionary<string, WorkflowValue> values, string summary) {
		if (stage.Context == WorkflowContext.Continue) return run;
		string text = ReportText(run, stage, entry, sits, values, summary);
		var (frame, key) = Address(run, sits.Conversation);
		return Update(run, frame, f => f with { Owed = new(f.Owed) { [key] = Join(f.Owed.GetValueOrDefault(key, ""), text) } });
	}

	private static string ReportText(
		WorkflowRun run, WorkflowStage stage, WorkflowFrame? entry, WorkflowFrame sits, Dictionary<string, WorkflowValue> values, string summary) =>
		$"Stage {Position(run, stage.Id, entry, sits)} {(stage.Context != WorkflowContext.Continue ? "ran in its own conversation and completed" : "completed")}.\nOutputs: "
		+ (values.Count == 0 ? "{}" : string.Join("\n", values.Select(output => $"{output.Key} = {output.Value.Render()}")))
		+ $"\nSummary: {summary}";

	/// <summary>A stage's place for agent-facing text: <c>"task" (entry 2 of 3: "refunds"), inside "group"</c>.</summary>
	internal static string Position(WorkflowRun run, string stage, WorkflowFrame? entry, WorkflowFrame? sits) {
		var parts = new List<string> { $"\"{stage}\"{Entry(run, entry)}" };
		for (var frame = sits; frame is { Parent.Length: > 0 }; frame = run.FrameOf(frame.Parent)) {
			parts.Add($"inside \"{frame.Stage}\"{Entry(run, frame)}");
		}
		return string.Join(", ", parts);
	}

	private static string Entry(WorkflowRun run, WorkflowFrame? frame) => frame is not { Entry: > 0 } ? ""
		: $" (entry {frame.Entry} of {run.EntryCount(frame)}: \"{WorkflowValue.Label(frame.Item)}\")";

	/// <summary>The conversation the run's stage takes its turns in, or <see langword="null"/> for main.</summary>
	public WorkflowConversationRef? TurnConversation(WorkflowRun run) => TurnConversation(run, definition);

	/// <summary>The conversation <paramref name="run"/>'s stage takes its turns in, or <see langword="null"/> for main.</summary>
	public static WorkflowConversationRef? TurnConversation(WorkflowRun run, WorkflowDefinition definition) =>
		TurnConversation(Live(run), definition.Stage(run.Stage));

	/// <summary>Where <paramref name="run"/> is, for agent-facing text.</summary>
	public static string Position(WorkflowRun run) {
		var live = Live(run);
		return live.IsEntryOf(run.Stage) ? Position(run, run.Stage, live, run.FrameOf(live.Parent)) : Position(run, run.Stage, null, live);
	}

	private static WorkflowConversationRef? TurnConversation(WorkflowFrame frame, WorkflowStage stage) =>
		frame.IsEntryOf(stage.Id) ? frame.Conversation : Own(frame, null, stage);

	// The conversation a stage sitting in record sits opens or uses; entry is its own record when it repeats.
	private static WorkflowConversationRef? Own(WorkflowFrame sits, WorkflowFrame? entry, WorkflowStage stage) =>
		stage.Reuse is { } reused ? new(sits.Id, reused)
		: stage.Context != WorkflowContext.Continue ? new((entry ?? sits).Id, stage.Id)
		: sits.Conversation;

	/// <summary>The conversation <paramref name="conversation"/> is a fork of: the one its opening stage sits in.</summary>
	public static WorkflowConversationRef? Source(WorkflowRun run, WorkflowConversationRef conversation) {
		var owner = run.FrameOf(conversation.Frame);
		return owner is null ? null
			: owner.IsEntryOf(conversation.Opener) ? run.FrameOf(owner.Parent)?.Conversation
			: owner.Conversation;
	}

	// Where the reports owed to a conversation are kept: its owning record and opener, or the root's empty key for main.
	private static (string Frame, string Key) Address(WorkflowRun run, WorkflowConversationRef? conversation) =>
		conversation is null ? (run.Frames[0].Id, "") : (conversation.Frame, conversation.Opener);

	private static string OwedTo(WorkflowRun run, WorkflowConversationRef? conversation) {
		var (frame, key) = Address(run, conversation);
		return run.FrameOf(frame)?.Owed.GetValueOrDefault(key, "") ?? "";
	}

	private static WorkflowRun ClearOwed(WorkflowRun run, WorkflowConversationRef? conversation) {
		var (frame, key) = Address(run, conversation);
		return Update(run, frame, f => f.Owed.ContainsKey(key) ? f with { Owed = Without(f.Owed, key) } : f);
	}

	private static (WorkflowRun, WorkflowFrame) AddFrame(WorkflowRun run, WorkflowFrame parent, WorkflowStage stage, int entry, string item) {
		string id = $"{run.Id}/{run.NextFrame}";
		var frame = NewFrame(id, parent.Id, stage.Id, entry, item, null);
		frame = frame with { Conversation = Own(parent, entry > 0 ? frame : null, stage) };
		return (run with { Frames = [.. run.Frames, frame], NextFrame = run.NextFrame + 1 }, frame);
	}

	private static WorkflowFrame NewFrame(string id, string parent, string stage, int entry, string item, WorkflowConversationRef? conversation) => new() {
		Id = id,
		Parent = parent,
		Stage = stage,
		Entry = entry,
		Item = item,
		Conversation = conversation,
		Outputs = [],
		Loops = [],
		Streaks = [],
		Owed = [],
		Opened = [],
		Prompted = [],
	};

	/// <summary>The innermost record the run is inside.</summary>
	internal static WorkflowFrame Live(WorkflowRun run) => run.FrameOf(run.Frame)!;

	/// <summary>The record whose list holds the run's stage.</summary>
	internal static WorkflowFrame Scope(WorkflowRun run) {
		var live = Live(run);
		return live.IsEntryOf(run.Stage) ? run.FrameOf(live.Parent)! : live;
	}

	private static IEnumerable<WorkflowFrame> Below(WorkflowRun run, string id) {
		foreach (var child in run.Frames.Where(f => f.Parent == id)) {
			yield return child;
			foreach (var below in Below(run, child.Id)) yield return below;
		}
	}

	// Drops the records and everything below them.
	private static WorkflowRun Discard(WorkflowRun run, IEnumerable<string> ids) {
		var gone = ids.SelectMany(id => Below(run, id).Select(f => f.Id).Append(id)).ToHashSet(StringComparer.Ordinal);
		return gone.Count == 0 ? run : run with { Frames = [.. run.Frames.Where(f => !gone.Contains(f.Id))] };
	}

	internal static WorkflowRun Update(WorkflowRun run, string id, Func<WorkflowFrame, WorkflowFrame> change) =>
		run with { Frames = [.. run.Frames.Select(frame => frame.Id == id ? change(frame) : frame)] };

	private static Dictionary<string, T> Without<T>(Dictionary<string, T> map, string key) {
		var copy = new Dictionary<string, T>(map, StringComparer.Ordinal);
		copy.Remove(key);
		return copy;
	}

	private string Following(WorkflowStage stage) {
		var list = definition.List(stage);
		int index = list.ToList().IndexOf(stage);
		return index + 1 < list.Count ? list[index + 1].Id : WorkflowSchema.Done;
	}
}
