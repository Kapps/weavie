using System.Text.Json;
using Weavie.Workflows;
using Xunit;

namespace Weavie.Workflows.Tests;

public sealed class WorkflowContinuationTransitionsTests {
	private const string Flow = """
		id: flow
		description: d
		inputs: { task: text }
		summary: Summarise it.
		stages:
		  - id: draft
		    run: { prompt: "draft {{inputs.task}}" }
		    outputs: { pr: pr, files: list }
		    then:
		      ask: Ship it?
		      by: user
		      choices: { ship: watch, stop: done }
		  - id: watch
		    if: { ask: Watch it?, by: user }
		    workflow:
		      id: watch-pr
		      args: { pr: "{{draft.pr}}", files: "{{draft.files}}", title: "{{inputs.task}} at {{run.documents}}" }
		  - id: after
		    run: { prompt: after }
		""";

	private static readonly WorkflowDefinition Definition = WorkflowReader.Read(Flow, "flow").Definition
		?? throw new InvalidOperationException(string.Join("\n", WorkflowReader.Read(Flow, "flow").Diagnostics));

	private static readonly WorkflowTransitions Machine = new(Definition, TestWorkflows.Environment());

	private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement;

	private static WorkflowRun Started() => Machine.Start(TestWorkflows.Start with {
		Inputs = WorkflowTransitions.ReadInputs(Definition, Json("""{"task":"auth"}"""), TestWorkflows.Files(Path.GetTempPath())),
	}).Run;

	private static WorkflowStep AtWatch(string outputs, string feedback) {
		var asked = Machine.Complete(Started(), Json(outputs), "drafted").Step.Run;
		var watch = Machine.Answer(asked, asked.Asked!.Id, "ship", feedback).Run;
		return Machine.Answer(watch, watch.Asked!.Id, "yes", "");
	}

	[Fact]
	public void ReachingAContinuationKeepsItsStageOpenAndPassesTheRenderedArgs() {
		var step = AtWatch("""{"pr":"https://github.com/o/r/pull/1","files":["a","b"]}""", "keep it small");
		Assert.Equal(("watch", WorkflowPhase.Open, null), (step.Run.Stage, step.Run.Phase, step.Run.Kickoff));
		var continuation = Assert.IsType<WorkflowEffect.ContinueIn>(Assert.Single(step.Effects, e => e is not WorkflowEffect.EnterStage));
		Assert.Equal("watch-pr", continuation.Workflow);
		Assert.Equal("https://github.com/o/r/pull/1", continuation.Inputs.GetProperty("pr").GetString());
		Assert.Equal(["a", "b"], continuation.Inputs.GetProperty("files").EnumerateArray().Select(item => item.GetString()));
		Assert.Equal($"auth at {step.Run.DocumentsDirectory}", continuation.Inputs.GetProperty("title").GetString());
		Assert.EndsWith("keep it small", continuation.Note, StringComparison.Ordinal);
		Assert.Equal(WorkflowVisitState.Running, step.Run.Visits.Last(v => v.Stage == "watch").State);
	}

	[Fact]
	public void ContinuedInEndsTheRunAsDoneWithNoSummaryOrNotice() {
		var open = AtWatch("""{"pr":"https://github.com/o/r/pull/1","files":[]}""", "").Run;
		var done = Machine.ContinuedIn(open);
		Assert.Empty(done.Effects);
		Assert.Equal((WorkflowPhase.Done, null, ""), (done.Run.Phase, done.Run.Kickoff, done.Run.Note));
		var visit = done.Run.Visits.Last(v => v.Stage == "watch");
		Assert.Equal((WorkflowVisitState.Done, "continued in watch-pr"), (visit.State, visit.Summary));
		Assert.NotNull(visit.Ended);
		Assert.DoesNotContain(done.Run.Visits, v => v.Stage == "after");
	}

	[Fact]
	public void ASkippedContinuationFallsThroughToTheNextStage() {
		var asked = Machine.Complete(Started(), Json("""{"pr":"https://github.com/o/r/pull/1","files":[]}"""), "drafted").Step.Run;
		var watch = Machine.Answer(asked, asked.Asked!.Id, "ship", "").Run;
		var skipped = Machine.Answer(watch, watch.Asked!.Id, "no", "");
		Assert.Equal(("after", WorkflowPhase.Open), (skipped.Run.Stage, skipped.Run.Phase));
		Assert.DoesNotContain(skipped.Effects, e => e is WorkflowEffect.ContinueIn);
	}

	[Fact]
	public void AContinuationWhoseArgIsMissingPausesAtItsStageAndResumeContinuesOnceItIsThere() {
		var paused = Machine.Jump(Started(), "watch").Run;
		Assert.Equal(("watch", WorkflowPhase.Paused), (paused.Stage, paused.Phase));
		Assert.Contains("{{draft.pr}}", paused.PausedReason, StringComparison.Ordinal);
		Assert.Throws<WorkflowException>(() => Machine.ContinuedIn(paused));
		var reported = paused with {
			Frames = [paused.Frames[0] with { Outputs = new() { ["draft"] = new() { ["pr"] = new() { Text = "u" }, ["files"] = new() { Items = [] } } } }],
		};
		Assert.Contains(Machine.Resume(reported).Effects, e => e is WorkflowEffect.ContinueIn);
	}
}
