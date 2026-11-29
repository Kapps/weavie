using System.Text.Json;
using Weavie.TestSupport;
using Xunit;

namespace Weavie.Workflows.Tests;

// The shipped basic-task workflow, walked through its three routes with the decisions a model would give.
public sealed class BasicTaskWorkflowTests : IDisposable {
	private const string Pr = "https://github.com/acme/app/pull/7";

	private readonly TempDirectory _dir = new("weavie-basic-task");
	private readonly WorkflowTransitions _machine;
	private readonly string _report;

	public BasicTaskWorkflowTests() {
		var definition = TestWorkflows.Catalog(_dir.Combine("worktree"), _dir.Combine("personal")).List().Single(entry => entry.Id == "basic-task").Definition!;
		_machine = new WorkflowTransitions(definition, TestWorkflows.Environment(_dir.Combine("worktree"), _dir.Combine("documents")));
		_report = _dir.WriteFile("documents/review.md", "- bug: open");
	}

	public void Dispose() => _dir.Dispose();

	private WorkflowRun Complete(WorkflowRun run, object outputs) {
		var completion = _machine.Complete(run.Kickoff is { } kickoff ? WorkflowTransitions.Claim(run, kickoff) : run,
			JsonSerializer.SerializeToElement(outputs), $"did {run.Stage}");
		Assert.Empty(completion.Errors);
		return completion.Step.Run;
	}

	private WorkflowRun Decide(WorkflowRun run, string choice) => _machine.Resolve(run, new WorkflowDecisionResult.Answered(choice, 1), 0.8).Run;

	private const string Task = "make the tab strip scroll";

	private WorkflowRun Changed(string kind, string visible) => Complete(
		_machine.Start(TestWorkflows.Start with { Prompt = new WorkflowPrompt { Text = Task, Images = [] } }).Run, new { kind, visible });

	[Fact]
	public void ATrivialChangeSkipsTheReviewAndTheVideoAndEndsOnTheChecks() {
		var run = Decide(Changed("typo", "none"), "no");
		Assert.Equal("draft-pr", run.Stage);

		run = Decide(Complete(run, new { pr = Pr }), "no");
		Assert.Equal("watch", run.Stage);
		Assert.Contains(Pr, run.Kickoff!.Text, StringComparison.Ordinal);
		Assert.Equal(WorkflowPhase.Done, Complete(run, new { }).Phase);
	}

	[Fact]
	public void ACleanReviewGoesStraightToTheDraftAndAVisibleChangeIsRecorded() {
		var run = Decide(Changed("feature", "a new tab strip"), "yes");
		Assert.Equal(("review", "reviewed › review"), (run.Stage, run.Path()));
		Assert.Contains(Task, run.Kickoff!.Text, StringComparison.Ordinal);

		run = Decide(Complete(run, new { report = new[] { _report } }), "clean");
		Assert.Equal("draft-pr", run.Stage);
		Assert.Equal("video", Decide(Complete(run, new { pr = Pr }), "yes").Stage);
	}

	[Fact]
	public void OpenFindingsLoopThroughAddressAndRecheckUntilTheLimitAsksTheUser() {
		var run = Decide(Complete(Decide(Changed("bug fix", "none"), "yes"), new { report = new[] { _report } }), "fix");
		Assert.Equal("address", run.Stage);

		for (int pass = 0; pass < 2; pass++) {
			run = Complete(run, new { });
			Assert.Equal("recheck", run.Stage);
			run = Decide(Complete(run, new { report = new[] { _report } }), "fix");
			Assert.Equal("address", run.Stage);
		}

		run = Decide(Complete(Complete(run, new { }), new { report = new[] { _report } }), "fix");
		Assert.NotNull(run.Asked);
		Assert.Equal("draft-pr", _machine.Answer(run, "clean", "").Run.Stage);
	}
}
