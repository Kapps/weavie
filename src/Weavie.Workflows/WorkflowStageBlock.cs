using System.Text;

namespace Weavie.Workflows;

/// <summary>The short block each agent turn carries while a run is live, so the stage survives compaction.</summary>
internal static class WorkflowStageBlock {
	/// <summary>
	/// The block for <paramref name="run"/>, or empty when no run is live; <paramref name="continued"/> names the stage
	/// whose conversation, holding its earlier work, the turn continues.
	/// </summary>
	public static string Compose(WorkflowRun? run, WorkflowDefinition? definition, WorkflowVocabulary words, bool ownsStage, WorkflowStage? continued) {
		if (run is null || run.IsFinished || definition is null) {
			return "";
		}

		var stage = definition.Stage(run.Stage);
		bool independent = stage.Run is not null && WorkflowTransitions.TurnConversation(run, definition) is not null;
		var text = new StringBuilder()
			.Append($"[{words.Host} workflow] Run {run.Id} of workflow \"{run.WorkflowId}\" is at stage {WorkflowTransitions.Position(run)}. ");
		if (continued is not null && run.Phase == WorkflowPhase.Open) text.Append(continued == stage
			? $"Stage \"{stage.Id}\" has opened again; your earlier work on it is above. "
			: $"Stage \"{stage.Id}\" continues the conversation of stage \"{continued.Id}\"; that work is above. ");
		if (independent && !ownsStage) text.Append($"The stage runs in its own conversation; only that conversation can call {words.CompleteStage} or {words.FailStage} for it. ");
		text.Append(run.Phase switch {
			WorkflowPhase.Open when independent && !ownsStage => $"Keep helping the user; {words.Host} will send its result here.",
			WorkflowPhase.Open when stage.Continuation is { } continuation => $"{words.Host} is continuing the run in workflow \"{continuation.Workflow}\"; wait for its next message.",
			WorkflowPhase.Open => OpenInstructions(stage, words),
			WorkflowPhase.Asking when independent && ownsStage => $"{words.Host} is asking the user in the main conversation; wait for its answer.",
			WorkflowPhase.Asking => AnswerRules(run, words),
			WorkflowPhase.Deciding => $"{words.Host} is deciding what comes next; wait for its next message.",
			WorkflowPhase.Paused => $"The run is paused: {run.PausedReason} Only the user resumes, jumps, or cancels it ({words.RunCommand} {words.Resume}, {words.JumpToStage}, or {words.Cancel} with run \"{run.Id}\"), and only when they say so.",
			_ => "",
		});
		text.Append($" Shared documents: {run.DocumentsDirectory}. Sessions started from this run share this folder; use it for documents that must cross worktrees.");
		return text.ToString();
	}

	/// <summary>Tells the agent to put the run's question to the user: why it is asked, from which stage, and where each answer leads.</summary>
	public static string PutToUser(WorkflowRun run, WorkflowDefinition definition, WorkflowEnvironment environment) {
		var asked = run.Asked!;
		var stage = definition.Stage(run.Stage);
		var text = new StringBuilder()
			.Append($"{environment.Words.Host} now asks the user: {asked.Question} (answers: {string.Join(", ", asked.Choices)}; question {asked.Id}), ")
			.Append($"from stage {WorkflowTransitions.Position(run)}. ")
			.Append(asked.Reason.Length == 0
				? "The workflow always asks the user this.\n"
				: $"{environment.Words.Host} normally decides this itself, but {asked.Reason}.\n");
		foreach (string choice in asked.Choices) {
			text.Append($"- {choice} {Meaning(definition, stage, run.Decision, choice)}\n");
		}
		text.Append('\n');
		if (environment.OpenReviewItem()) {
			text.Append($"If the question is about a document or file, call {environment.Words.OpenFile} with preview, rendered, and focus true on the main one only, and link any others in your reply. ");
		}
		return text.Append(asked.Reason.Length == 0 ? "" : "Open with one line saying why the user is being asked: the workflow couldn't decide, and why. ")
			.Append("The user may be reading this question on its own: earlier stages' replies and findings can be folded out of view. ")
			.Append("Put the question to the user with what they need to answer it and what each answer leads to, and end your turn.")
			.ToString();
	}

	// What answering choice does: where the run goes, then the choice's description.
	private static string Meaning(WorkflowDefinition definition, WorkflowStage stage, WorkflowDecisionKind? kind, string choice) {
		if (kind == WorkflowDecisionKind.If) {
			return choice == WorkflowTransitions.Yes ? $"(runs stage \"{stage.Id}\")" : $"(skips stage \"{stage.Id}\")";
		}
		var picked = ((WorkflowThen.Decide)stage.Then).Choices.First(c => c.Name == choice);
		var parent = definition.Parent(stage);
		string leads = picked.Target == WorkflowSchema.Done
			? parent is null ? "finishes the run" : parent.Repeats ? $"finishes this entry of \"{parent.Id}\"" : $"finishes \"{parent.Id}\" and moves on"
			: picked.Target != stage.Id ? $"goes to stage \"{picked.Target}\""
			: stage.Run is null || stage.Repeats ? "starts this stage again" : "reopens this stage";
		return picked.Description is null ? $"({leads})" : $"({leads}): {picked.Description}";
	}

	private static string OpenInstructions(WorkflowStage stage, WorkflowVocabulary words) {
		string outputs = stage.Outputs.Count == 0
			? "with no outputs ({})"
			: "with outputs " + string.Join(", ", stage.Outputs.Select(o => $"\"{o.Name}\" ({o.Type.ToString().ToLowerInvariant()})"));
		return $"Do the stage's work, talking with the user when it needs them. When it is truly finished, call {words.CompleteStage} {outputs} and a short summary of what you did and found (decisions read it), then end your turn; {words.Host} starts the next stage. If you can't finish it, call {words.FailStage} with the reason.";
	}

	private static string AnswerRules(WorkflowRun run, WorkflowVocabulary words) {
		var asked = run.Asked!;
		return $"{words.Host} is asking the user question {asked.Id}: \"{asked.Question}\" (answers: {string.Join(", ", asked.Choices)})"
			+ (asked.Reason.Length == 0 ? ". " : $"; {asked.Reason}. ")
			+ $"Never answer for the user. Only when the user explicitly gives one of those answers, call {words.RunCommand} "
			+ $"{words.Answer} with run \"{run.Id}\", question {asked.Id}, their choice, and their own words as feedback (empty when they gave none).";
	}
}
