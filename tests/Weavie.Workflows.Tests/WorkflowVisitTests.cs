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

	[Fact]
	public void VisitsSurviveTheRunDocument() {
		var run = Complete(_machine.Start(TestWorkflows.Start).Run, "changed");

		Assert.Equal(run.Visits, WorkflowRunDocument.Read(WorkflowRunDocument.Write(run))!.Visits);
	}
}
