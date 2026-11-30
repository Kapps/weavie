using System.Text.Json;
using Weavie.TestSupport;
using Xunit;

namespace Weavie.Workflows.Tests;

// The shipped workflows, walked through their routes with the decisions a model or the user would give.
public sealed class BuiltInWorkflowTests : IDisposable {
	private const string Pr = "https://github.com/acme/app/pull/7";

	private readonly TempDirectory _dir = new("weavie-built-in-workflows");
	private readonly string _report;
	private WorkflowTransitions _machine;

	public BuiltInWorkflowTests() {
		_machine = Machine("basic-task");
		_report = _dir.WriteFile("documents/review.md", "- bug: open");
	}

	private WorkflowTransitions Machine(string id) => new(
		TestWorkflows.Catalog(_dir.Combine("worktree"), _dir.Combine("personal")).List().Single(entry => entry.Id == id).Definition!,
		TestWorkflows.Environment(_dir.Combine("worktree"), _dir.Combine("documents")));

	public void Dispose() => _dir.Dispose();

	private WorkflowRun Complete(WorkflowRun run, object outputs) {
		var completion = _machine.Complete(run.Kickoff is { } kickoff ? WorkflowTransitions.Claim(run, kickoff) : run,
			JsonSerializer.SerializeToElement(outputs), $"did {run.Stage}");
		Assert.Empty(completion.Errors);
		return completion.Step.Run;
	}

	private WorkflowRun Decide(WorkflowRun run, string choice) => _machine.Resolve(run, new WorkflowDecisionResult.Answered(choice, 1), 0.8).Run;

	private const string Task = "make the tab strip scroll";

	private WorkflowRun Started() => _machine.Start(TestWorkflows.Start with { Prompt = new WorkflowPrompt { Text = Task, Images = [] } }).Run;

	private WorkflowRun Changed(string kind, string visible) => Complete(Started(), new { kind, visible });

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
	public void OnlyABugOrWarnStillOpenAfterTheFixAsksTheUser() {
		var run = Decide(Complete(Decide(Changed("bug fix", "none"), "yes"), new { report = new[] { _report } }), "fix");
		Assert.Equal("address", run.Stage);

		var rechecked = Complete(Complete(run, new { }), new { report = new[] { _report } });
		Assert.Equal("recheck", rechecked.Stage);
		var clean = Decide(rechecked, "clean");
		Assert.Equal(("draft-pr", null), (clean.Stage, clean.Asked));

		run = Complete(Decide(rechecked, "open"), new { });
		Assert.Equal("escalate", run.Stage);
		Assert.Equal(["fix", "proceed"], run.Asked!.Choices);
		Assert.Equal("address", _machine.Answer(run, "fix", "").Run.Stage);
		Assert.Equal("draft-pr", _machine.Answer(run, "proceed", "").Run.Stage);
	}

	[Fact]
	public void SpecDrivenAsksOnceForTheDesignThenBuildsEachTaskAndFixesFindingsBeforeTheDraft() {
		_machine = Machine("spec-driven");
		string design = _dir.WriteFile("documents/design.md", "why"), requirements = _dir.WriteFile("documents/requirements.md", "what");
		var run = Complete(Started(), new { });
		Assert.Equal("plan", run.Stage);

		run = Complete(run, new { design = new[] { design }, requirements = new[] { requirements }, tasks = new[] { "model", "view" }, visible = "none" });
		Assert.Equal(["approve", "revise", "rethink"], run.Asked!.Choices);
		run = _machine.Answer(run, "approve", "").Run;
		Assert.Equal("implement 1/2", run.Path());

		run = Complete(Complete(run, new { }), new { });
		Assert.Equal("review", run.Stage);
		run = Decide(Complete(run, new { report = new[] { _report } }), "fix");
		Assert.Equal("address", run.Stage);
		run = Complete(run, new { });
		Assert.Equal("recheck", run.Stage);
		run = Decide(Complete(run, new { report = new[] { _report } }), "clean");
		Assert.Equal(("draft-pr", null), (run.Stage, run.Asked));
		Assert.Equal("watch", Decide(Complete(run, new { pr = Pr }), "no").Stage);
	}
}
