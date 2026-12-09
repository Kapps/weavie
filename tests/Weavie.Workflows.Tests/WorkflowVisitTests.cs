using System.Text.Json;
using Weavie.Workflows;
using Xunit;

namespace Weavie.Workflows.Tests;

public sealed class WorkflowVisitTests {
	private const string Flow = """
		id: flow
		description: two plain stages
		stages:
		  - id: change
		    run: { prompt: "change it" }
		  - id: review
		    role: reviewer
		    context: fresh
		    run: { prompt: "review it" }
		""";

	private readonly ManualTime _time = new();
	private readonly WorkflowTransitions _machine;

	public WorkflowVisitTests() {
		var read = WorkflowReader.Read(Flow, "flow");
		_machine = new(read.Definition ?? throw new InvalidOperationException(string.Join("\n", read.Diagnostics)),
			TestWorkflows.Environment() with { Time = _time });
	}

	private WorkflowRun Complete(WorkflowRun run, string summary) =>
		_machine.Complete(run, JsonDocument.Parse("{}").RootElement, summary).Step.Run;

	[Fact]
	public void StartingAStageOpensARunningVisit() {
		var visit = Assert.Single(_machine.Start(TestWorkflows.Start).Run.Visits);

		Assert.Equal(new WorkflowVisit {
			Id = 1,
			Parent = 0,
			Stage = "change",
			Kind = WorkflowVisitKind.Work,
			Task = 0,
			Item = "",
			Pass = 1,
			State = WorkflowVisitState.Running,
			Summary = "",
			Reason = "",
			Role = null,
			Context = WorkflowContext.Continue,
			OwnConversation = false,
			Started = ManualTime.Epoch,
			Ended = null,
			Attempts = 0,
		}, visit);
	}

	[Fact]
	public void CompletingAStageClosesItsVisitAndOpensTheNext() {
		var run = _machine.Start(TestWorkflows.Start).Run;
		_time.Now = ManualTime.Epoch.AddMinutes(10);

		run = Complete(run, "Fixed in the status machine.");

		Assert.Collection(run.Visits,
			change => {
				Assert.Equal((WorkflowVisitState.Done, "Fixed in the status machine."), (change.State, change.Summary));
				Assert.Equal((ManualTime.Epoch, ManualTime.Epoch.AddMinutes(10)), (change.Started, change.Ended));
			},
			review => {
				Assert.Equal((2, "review", WorkflowVisitState.Running), (review.Id, review.Stage, review.State));
				Assert.Equal(("reviewer", WorkflowContext.Fresh, true), (review.Role, review.Context, review.OwnConversation));
				Assert.Equal(ManualTime.Epoch.AddMinutes(10), review.Started);
			});
	}

	[Fact]
	public void TheLastStageClosesItsVisitWhenTheRunFinishes() {
		var run = Complete(Complete(_machine.Start(TestWorkflows.Start).Run, "changed"), "no findings");

		Assert.Equal(WorkflowPhase.Done, run.Phase);
		Assert.All(run.Visits, visit => Assert.Equal(WorkflowVisitState.Done, visit.State));
		Assert.Equal(["changed", "no findings"], run.Visits.Select(visit => visit.Summary));
	}

	private const string Shaped = """
		id: shaped
		description: a task list, a review loop in a group, and a skipped stage
		stages:
		  - id: plan
		    run: { prompt: plan }
		    outputs: { tasks: list }
		  - id: implement
		    foreach: "{{plan.tasks}}"
		    run: { prompt: "do {{implement.item}}" }
		  - id: reviewed
		    if: "Is it more than docs?"
		    stages:
		      - id: review
		        context: fresh
		        run: { prompt: review }
		        then: { ask: "Any open?", choices: { clean: done, fix: address } }
		      - id: address
		        run: { prompt: address }
		      - id: recheck
		        context: { reuse: review }
		        run: { prompt: recheck }
		        then: { ask: "Still open?", choices: { clean: done, fix: address } }
		  - id: video
		    if: "Does a user see it?"
		    run: { prompt: video }
		  - id: approve
		    run: { prompt: approve }
		    then: { ask: "Approve?", by: user, choices: { approve: done, revise: approve } }
		""";

	private WorkflowTransitions ShapedMachine() {
		var read = WorkflowReader.Read(Shaped, "shaped");
		return new(read.Definition ?? throw new InvalidOperationException(string.Join("\n", read.Diagnostics)),
			TestWorkflows.Environment() with { Time = _time });
	}

	private static WorkflowRun Done(WorkflowTransitions machine, WorkflowRun run, string outputs, string summary) {
		var completion = machine.Complete(run.Kickoff is { } kickoff ? WorkflowTransitions.Claim(run, kickoff) : run,
			JsonDocument.Parse(outputs).RootElement, summary);
		Assert.Empty(completion.Errors);
		return completion.Step.Run;
	}

	private static WorkflowRun Decide(WorkflowTransitions machine, WorkflowRun run, string choice) =>
		machine.Resolve(run, new WorkflowDecisionResult.Answered(choice, 1), 0.8).Run;

	[Fact]
	public void VisitsFollowListsGroupsLoopsAndSkips() {
		var machine = ShapedMachine();
		var run = Done(machine, machine.Start(TestWorkflows.Start).Run, """{"tasks":["stamp rows","header bar"]}""", "planned");
		run = Done(machine, Done(machine, run, "{}", "rows stamped"), "{}", "bar drawn");
		run = Decide(machine, run, "yes");
		run = Decide(machine, Done(machine, run, "{}", "1 bug open"), "fix");
		run = Done(machine, Done(machine, run, "{}", "bug fixed"), "{}", "1 new warn");
		run = Decide(machine, run, "fix");
		run = Done(machine, Done(machine, run, "{}", "warn fixed"), "{}", "none open");
		run = Decide(machine, Decide(machine, run, "clean"), "no");

		Assert.Equal([
			(1, 0, "plan", WorkflowVisitKind.Work, 0, "", 1, WorkflowVisitState.Done, "planned"),
			(2, 0, "implement", WorkflowVisitKind.List, 0, "", 1, WorkflowVisitState.Done, ""),
			(3, 2, "implement", WorkflowVisitKind.Task, 1, "stamp rows", 1, WorkflowVisitState.Done, "rows stamped"),
			(4, 2, "implement", WorkflowVisitKind.Task, 2, "header bar", 1, WorkflowVisitState.Done, "bar drawn"),
			(5, 0, "reviewed", WorkflowVisitKind.Group, 0, "", 1, WorkflowVisitState.Done, ""),
			(6, 5, "review", WorkflowVisitKind.Work, 0, "", 1, WorkflowVisitState.Done, "1 bug open"),
			(7, 5, "address", WorkflowVisitKind.Work, 0, "", 1, WorkflowVisitState.Done, "bug fixed"),
			(8, 5, "recheck", WorkflowVisitKind.Work, 0, "", 1, WorkflowVisitState.Done, "1 new warn"),
			(9, 5, "address", WorkflowVisitKind.Work, 0, "", 2, WorkflowVisitState.Done, "warn fixed"),
			(10, 5, "recheck", WorkflowVisitKind.Work, 0, "", 2, WorkflowVisitState.Done, "none open"),
			(11, 0, "video", WorkflowVisitKind.Work, 0, "", 1, WorkflowVisitState.Skipped, ""),
			(12, 0, "approve", WorkflowVisitKind.Work, 0, "", 1, WorkflowVisitState.Running, ""),
		], run.Visits.Select(v => (v.Id, v.Parent, v.Stage, v.Kind, v.Task, v.Item, v.Pass, v.State, v.Summary)));
		Assert.Equal([true, false, true, false], run.Visits.Skip(5).Take(4).Select(v => v.OwnConversation));
		// The decision model said no to the video, and the row says who did.
		Assert.Equal("Host decided no", run.Visits[10].Reason);
		// So do the group it let in, and the review whose decision led on.
		Assert.Equal(("Host decided yes", "Host decided fix"), (run.Visits[4].Reason, run.Visits[5].Reason));
	}

	[Fact]
	public void AVisitWaitsOnItsDecisionButItsWorkEndsAtCompletion() {
		var machine = ShapedMachine();
		var run = Done(machine, machine.Start(TestWorkflows.Start).Run, """{"tasks":[]}""", "nothing to do");
		run = Decide(machine, Decide(machine, run, "no"), "no");
		_time.Now = ManualTime.Epoch.AddMinutes(5);
		run = Done(machine, run, "{}", "ready");
		_time.Now = ManualTime.Epoch.AddMinutes(30);

		var asking = run.Visits[^1];
		Assert.Equal((WorkflowVisitState.Asking, ManualTime.Epoch.AddMinutes(5)), (asking.State, asking.Ended));

		run = machine.Answer(run, "revise", "tighten it").Run;
		Assert.Equal((WorkflowVisitState.Running, null, 1), (run.Visits[^1].State, run.Visits[^1].Ended, run.Visits.Count(v => v.Stage == "approve")));

		run = machine.Answer(Done(machine, run, "{}", "tightened"), "approve", "").Run;
		Assert.Equal((WorkflowPhase.Done, WorkflowVisitState.Done, "tightened"), (run.Phase, run.Visits[^1].State, run.Visits[^1].Summary));
		Assert.Equal("you answered approve", run.Visits[^1].Reason);
		Assert.Equal(WorkflowVisitState.Done, run.Visits.Single(v => v.Stage == "implement").State);
	}

	[Fact]
	public void RejectedCompletionsCountAndPauseTheVisitUntilResumed() {
		var machine = ShapedMachine();
		var run = machine.Start(TestWorkflows.Start).Run;
		for (int i = 0; i < 3; i++) run = machine.Complete(run, JsonDocument.Parse("{}").RootElement, "no tasks given").Step.Run;

		var paused = Assert.Single(run.Visits);
		Assert.Equal((WorkflowVisitState.Paused, 3), (paused.State, paused.Attempts));
		Assert.StartsWith("Stage \"plan\" was rejected 3 times", paused.Reason);

		run = machine.Resume(run).Run;
		Assert.Equal((WorkflowVisitState.Running, "", 3), (Assert.Single(run.Visits).State, run.Visits[0].Reason, run.Visits[0].Attempts));
	}

	[Fact]
	public void AFailedStageResumesInTheSameVisit() {
		var machine = ShapedMachine();
		var run = machine.Fail(machine.Start(TestWorkflows.Start).Run, "no access").Run;
		Assert.Equal(WorkflowVisitState.Paused, Assert.Single(run.Visits).State);

		run = Done(machine, machine.Resume(run).Run, """{"tasks":[]}""", "planned");
		Assert.Equal((WorkflowVisitState.Done, "planned"), (run.Visits[0].State, run.Visits[0].Summary));
	}

	[Fact]
	public void JumpingAwayLeavesTheStageAndEverythingInIt() {
		var machine = ShapedMachine();
		var run = Done(machine, machine.Start(TestWorkflows.Start).Run, """{"tasks":["a","b"]}""", "planned");
		_time.Now = ManualTime.Epoch.AddMinutes(7);

		run = machine.Jump(run, "approve").Run;

		Assert.Equal([
			("plan", WorkflowVisitState.Done), ("implement", WorkflowVisitState.Left), ("implement", WorkflowVisitState.Left),
			("approve", WorkflowVisitState.Running),
		], run.Visits.Select(v => (v.Stage, v.State)));
		Assert.All(run.Visits.Skip(1).Take(2), visit => Assert.Equal(ManualTime.Epoch.AddMinutes(7), visit.Ended));
	}

	[Fact]
	public void JumpingToASiblingInAGroupLeavesOnlyTheStage() {
		var machine = ShapedMachine();
		var run = Decide(machine, Done(machine, machine.Start(TestWorkflows.Start).Run, """{"tasks":[]}""", "planned"), "yes");
		run = Decide(machine, Done(machine, run, "{}", "1 bug open"), "fix");

		run = machine.Jump(run, "review").Run;

		Assert.Equal([
			("reviewed", 0, 1, WorkflowVisitState.Running), ("review", 3, 1, WorkflowVisitState.Done),
			("address", 3, 1, WorkflowVisitState.Left), ("review", 3, 2, WorkflowVisitState.Running),
		], run.Visits.Skip(2).Select(v => (v.Stage, v.Parent, v.Pass, v.State)));
	}

	[Fact]
	public void CancellingEndsEveryOpenVisit() {
		var machine = ShapedMachine();
		var run = Decide(machine, Done(machine, machine.Start(TestWorkflows.Start).Run, """{"tasks":[]}""", "planned"), "yes");

		run = WorkflowTransitions.Cancel(run, ManualTime.Epoch.AddHours(1)).Run;

		Assert.Equal([WorkflowVisitState.Done, WorkflowVisitState.Done, WorkflowVisitState.Cancelled, WorkflowVisitState.Cancelled],
			run.Visits.Select(v => v.State));
		Assert.Equal(ManualTime.Epoch.AddHours(1), run.Visits[^1].Ended);
	}

	[Fact]
	public void VisitsSurviveTheRunDocument() {
		var run = Complete(_machine.Start(TestWorkflows.Start).Run, "changed");

		Assert.Equal(run.Visits, WorkflowRunDocument.Read(WorkflowRunDocument.Write(run))!.Visits);
	}
}
