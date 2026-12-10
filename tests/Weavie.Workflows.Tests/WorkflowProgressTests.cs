using System.Text.Json;
using Weavie.TestSupport;
using Xunit;
using static Weavie.Workflows.WorkflowProgressState;

namespace Weavie.Workflows.Tests;

// Progress through the shipped workflows as written, read from their runs' visit logs.
public sealed class WorkflowProgressTests : IDisposable {
	private readonly TempDirectory _dir = new("weavie-workflow-progress");
	private WorkflowDefinition _definition = null!;
	private WorkflowTransitions _machine = null!;

	public void Dispose() => _dir.Dispose();

	private WorkflowRun Start(string id) {
		_definition = TestWorkflows.Catalog(_dir.Combine("worktree"), _dir.Combine("personal")).List().Single(entry => entry.Id == id).Definition!;
		_machine = new(_definition, TestWorkflows.Environment(_dir.Combine("worktree"), _dir.Combine("documents")));
		return _machine.Start(TestWorkflows.Start with { Prompt = new WorkflowPrompt { Text = "fix it", Images = [] } }).Run;
	}

	private WorkflowRun Complete(WorkflowRun run, object outputs, string summary) {
		var completion = _machine.Complete(run.Kickoff is { } kickoff ? WorkflowTransitions.Claim(run, kickoff) : run,
			JsonSerializer.SerializeToElement(outputs), summary);
		Assert.Empty(completion.Errors);
		return completion.Step.Run;
	}

	// basic-task at its change stage: the investigation left nothing for the user to decide.
	private WorkflowRun AtChange() => Complete(Start("basic-task"), new { decisions = Array.Empty<string>() }, "nothing to decide");

	private WorkflowRun Decide(WorkflowRun run, string choice) => _machine.Resolve(run, new WorkflowDecisionResult.Answered(choice, 1), 0.8).Run;

	private IEnumerable<(string, WorkflowProgressState)> States(WorkflowRun run) =>
		WorkflowProgress.Of(_definition, run).Select(item => (item.Stage, item.State));

	[Fact]
	public void AnEmptyTaskListEndsWithoutAskingItsThen() {
		var run = AtChange();

		Assert.Equal([("investigate", Done), ("propose", Done), ("change", Current)], States(run).Take(3));
	}

	[Fact]
	public void BasicTaskListsEachStageWithWorkWithTheGroupFlattened() {
		var run = Start("basic-task");

		Assert.Equal([("investigate", Current), ("propose", Todo), ("change", Todo), ("review", Todo), ("address", Todo), ("recheck", Todo), ("draft-pr", Todo), ("video", Todo), ("watch", Todo)],
			States(run));
	}

	[Fact]
	public void BasicTaskShowsOutcomesAndTheLatestPassOfALoop() {
		var run = Decide(Complete(AtChange(), new { kind = "bug fix", scope = "one file", visible = "none", decisions = "none" }, "Fixed in the status machine.\nDetails follow."), "yes");
		run = Decide(Complete(run, new { open = "1" }, "1 bug open"), "fix");
		run = Decide(Complete(Complete(run, new { }, "bug fixed"), new { open = "2" }, "1 new warn"), "fix");

		var progress = WorkflowProgress.Of(_definition, run);
		Assert.Equal([("investigate", Done), ("propose", Done), ("change", Done), ("review", Done), ("address", Current), ("recheck", Done), ("draft-pr", Todo), ("video", Todo), ("watch", Todo)],
			progress.Select(item => (item.Stage, item.State)));
		Assert.Equal(("Fixed in the status machine.", 3), (progress[2].Outcome, progress[2].Visit));
		Assert.Equal(run.Visits[^1].Id, progress[4].Visit);
	}

	[Fact]
	public void AFinishedGroupComesToItsLatestStagesOutcome() {
		var run = Decide(Complete(AtChange(), new { kind = "bug fix", scope = "one file", visible = "none", decisions = "none" }, "fixed"), "yes");
		run = Decide(Complete(run, new { open = "1" }, "1 bug open"), "fix");
		run = Decide(Complete(Complete(run, new { }, "bug fixed"), new { open = "none" }, "All clear\nDetails."), "clean");

		var group = run.Visits.Single(visit => visit.Stage == "reviewed");
		Assert.Equal((WorkflowVisitState.Done, ""), (group.State, group.Summary));
		Assert.Equal("All clear\nDetails.", WorkflowProgress.Outcome(run, group));
	}

	[Fact]
	public void AGroupWaitingOnItsIfShowsOnItsFirstStage() {
		var run = Complete(AtChange(), new { kind = "bug fix", scope = "one file", visible = "none", decisions = "none" }, "fixed");
		var group = run.Visits.Single(visit => visit.Stage == "reviewed");
		Assert.Equal(WorkflowVisitState.Deciding, group.State);
		var review = WorkflowProgress.Of(_definition, run)[3];
		Assert.Equal((Current, group.Id), (review.State, review.Visit));

		var asking = _machine.Resolve(run, new WorkflowDecisionResult.Answered("yes", 0.3), 0.8).Run;
		Assert.Equal([("change", Done), ("review", NeedsYou), ("address", Todo)], States(asking).Skip(2).Take(3));
	}

	[Fact]
	public void AGroupAskingItsThenShowsOnTheStageItVisitedLatest() {
		var read = WorkflowReader.Read("""
			id: looped
			description: a group that loops back, then asks
			stages:
			  - id: group
			    stages:
			      - id: a
			        run: { prompt: a }
			        then: { ask: "Go on?", by: user, choices: { on: b, finish: done } }
			      - id: b
			        run: { prompt: b }
			        then: { ask: "Back?", by: user, choices: { back: a, finish: done } }
			    then: { ask: "Ship?", by: user, choices: { ship: done, redo: group } }
			""", "looped");
		_definition = read.Definition ?? throw new InvalidOperationException(string.Join("\n", read.Diagnostics));
		_machine = new(_definition, TestWorkflows.Environment(_dir.Combine("worktree"), _dir.Combine("documents")));
		var run = _machine.Start(TestWorkflows.Start).Run;
		run = _machine.Answer(Complete(run, new { }, "a once"), "on", "").Run;
		run = _machine.Answer(Complete(run, new { }, "b once"), "back", "").Run;
		run = _machine.Answer(Complete(run, new { }, "a again"), "finish", "").Run;

		Assert.Equal(WorkflowVisitState.Asking, run.Visits.Single(visit => visit.Kind == WorkflowVisitKind.Group).State);
		Assert.Equal([("a", NeedsYou), ("b", Done)], States(run));
	}

	[Fact]
	public void ASkippedGroupAndStageShowAsSkipped() {
		var run = Decide(Complete(AtChange(), new { kind = "typo", scope = "one file", visible = "none", decisions = "none" }, "typo fixed"), "no");
		run = Decide(Complete(run, new { pr = "https://github.com/acme/app/pull/7" }, "opened"), "no");

		Assert.Equal([("investigate", Done), ("propose", Done), ("change", Done), ("review", Skipped), ("address", Skipped), ("recheck", Skipped), ("draft-pr", Done), ("video", Skipped), ("watch", Current)],
			States(run));
		var group = run.Visits.Single(visit => visit.Stage == "reviewed");
		Assert.All(WorkflowProgress.Of(_definition, run).Skip(3).Take(3), item => Assert.Equal(group.Id, item.Visit));
	}

	[Fact]
	public void SpecDrivenShowsTheQuestionForTheUserAndEachTask() {
		string design = _dir.WriteFile("documents/design.md", "why"), requirements = _dir.WriteFile("documents/requirements.md", "what");
		var run = Complete(Start("spec-driven"), new { }, "settled");
		run = Complete(run, new { design = new[] { design }, requirements = new[] { requirements }, tasks = new[] { "model", "view", "docs" }, visible = "none" }, "planned");
		Assert.Equal(NeedsYou, WorkflowProgress.Of(_definition, run)[1].State);

		run = Complete(_machine.Answer(run, "approve", "").Run, new { }, "model added");
		var implement = WorkflowProgress.Of(_definition, run)[2];
		Assert.Equal(("implement", Current, "model added"), (implement.Stage, implement.State, implement.Outcome));
		Assert.Equal([(1, "model", Done, "model added"), (2, "view", Current, ""), (3, "docs", Todo, "")],
			implement.Tasks.Select(task => (task.Task, task.Item, task.State, task.Outcome)));

		run = Complete(Complete(run, new { }, "view added"), new { }, "docs written");
		implement = WorkflowProgress.Of(_definition, run)[2];
		Assert.Equal((Done, "docs written"), (implement.State, implement.Outcome));
		Assert.All(implement.Tasks, task => Assert.Equal(Done, task.State));
		Assert.Equal(["model", "view", "docs"], implement.Tasks.Select(task => task.Item));
	}

	[Fact]
	public void APausedStageShowsAsFailed() {
		var started = Start("spec-driven");
		var run = _machine.Fail(started, "no access").Run;

		Assert.Equal(Failed, WorkflowProgress.Of(_definition, run)[0].State);
	}
}
