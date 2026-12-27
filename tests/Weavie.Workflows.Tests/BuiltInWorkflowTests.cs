using System.Text.Json;
using Weavie.TestSupport;
using Xunit;

namespace Weavie.Workflows.Tests;

// The shipped workflows, walked through their routes with the decisions a model or the user would give.
public sealed class BuiltInWorkflowTests : IDisposable {
	private const string Pr = "https://github.com/acme/app/pull/7";

	private readonly TempDirectory _dir = new("weavie-built-in-workflows");
	private WorkflowTransitions _machine;

	public BuiltInWorkflowTests() {
		_machine = Machine("basic-task");
	}

	private WorkflowTransitions Machine(string id) => new(Definition(id), Environment());

	private WorkflowEnvironment Environment() => TestWorkflows.Environment(_dir.Combine("worktree"), _dir.Combine("documents"));

	private WorkflowDefinition Definition(string id) =>
		TestWorkflows.Catalog(_dir.Combine("worktree"), _dir.Combine("personal")).List().Single(entry => entry.Id == id).Definition!;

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

	private WorkflowRun Changed(string kind, string visible) {
		var ready = Complete(Started(), new { decisions = Array.Empty<string>() });
		Assert.Equal("change", ready.Stage);
		return Complete(ready, new { kind, scope = "one file", visible, decisions = "none" });
	}

	[Fact]
	public void APendingDesignDecisionWaitsForApprovalOfTheRevisedProposal() {
		var run = Complete(Started(), new { decisions = new[] { "Choose the status indicator" } });
		Assert.Equal("propose", run.Stage);
		run = Complete(run, new { proposal = "Inline quota label" });
		Assert.Equal(WorkflowPhase.Asking, run.Phase);
		Assert.Contains("Inline quota label", run.Asked!.Question, StringComparison.Ordinal);

		run = _machine.Answer(run, "revise", "Use the existing circle").Run;
		Assert.Equal("propose", run.Stage);
		Assert.Contains("Use the existing circle", run.Kickoff!.Text, StringComparison.Ordinal);
		run = Complete(run, new { proposal = "Color the usage circle" });
		Assert.Equal(["approve", "revise"], run.Asked!.Choices);
		Assert.DoesNotContain("Inline quota label", run.Asked.Question, StringComparison.Ordinal);
		Assert.Contains("Color the usage circle", run.Asked.Question, StringComparison.Ordinal);
		run = _machine.Answer(run, "approve", "Center it vertically").Run;
		Assert.Equal("change", run.Stage);
		Assert.Contains("Color the usage circle", run.Kickoff!.Text, StringComparison.Ordinal);
		Assert.Contains("Center it vertically", run.Kickoff.Text, StringComparison.Ordinal);

		const string agreed = "Use the colored circle, centered vertically";
		var review = Decide(Complete(run, new { kind = "feature", scope = "one file", visible = "quota color", decisions = agreed }), "yes");
		Assert.Contains(agreed, review.Kickoff!.Text, StringComparison.Ordinal);
	}

	[Theory]
	[InlineData("basic-task")]
	[InlineData("spec-driven")]
	[InlineData("watch-pr")]
	public void ABuiltInWorkflowRaisesNoWarning(string id) =>
		Assert.Empty(TestWorkflows.Catalog(_dir.Combine("worktree"), _dir.Combine("personal")).Validate(id));

	[Fact]
	public void WatchPrWatchesTheGivenPullRequestWithTheLibraryScriptAndIsNotOfferedForAPrompt() {
		var entry = TestWorkflows.Catalog(_dir.Combine("worktree"), _dir.Combine("personal")).List().Single(entry => entry.Id == "watch-pr");
		Assert.False(entry.OfferedForPrompt);
		Assert.Equal([("pr", WorkflowValueType.Pr, false)], entry.Definition!.Inputs.Select(input => (input.Name, input.Type, input.Optional)));
		string prompt = Assert.Single(entry.Definition.Stages).Run!.Prompt!.Source;
		Assert.Contains("{{inputs.pr}}", prompt, StringComparison.Ordinal);
		Assert.Contains("`watch-pr` entry", prompt, StringComparison.Ordinal);
		Assert.Empty(entry.Definition.Roles);
	}

	// Each built-in ends by handing its pull request to watch-pr, whose roles and summary it then takes on.
	private static void ContinuesInWatchPr(WorkflowStep step) {
		Assert.Equal(("watch", WorkflowPhase.Open, null), (step.Run.Stage, step.Run.Phase, step.Run.Kickoff));
		var continuation = Assert.IsType<WorkflowEffect.ContinueIn>(Assert.Single(step.Effects, effect => effect is not WorkflowEffect.EnterStage));
		Assert.Equal(("watch-pr", Pr), (continuation.Workflow, continuation.Inputs.GetProperty("pr").GetString()));
	}

	private WorkflowStep DecideStep(WorkflowRun run, string choice) => _machine.Resolve(run, new WorkflowDecisionResult.Answered(choice, 1), 0.8);

	[Theory]
	[InlineData("basic-task")]
	[InlineData("spec-driven")]
	public void ABuiltInWorkflowAsksForTheDefaultSummary(string id) =>
		Assert.Equal(WorkflowReader.DefaultSummary, Definition(id).Summary);

	[Fact]
	public void AnIfIsAskedWithoutTheSummaryOfTheStageBeforeIt() {
		var drafting = Decide(Changed("typo", "none"), "no");
		var asked = _machine.Complete(WorkflowTransitions.Claim(drafting, drafting.Kickoff!),
			JsonSerializer.SerializeToElement(new { pr = Pr }), "opened the draft; no finding is open").Step;
		var plan = Assert.Single(asked.Effects.OfType<WorkflowEffect.Decide>()).Plan;
		Assert.Contains("meaningfully alters", plan.Question, StringComparison.Ordinal);
		Assert.Equal("", plan.Summary);
	}

	[Fact]
	public void ATrivialChangeSkipsTheReviewAndTheVideoAndEndsOnTheChecks() {
		var run = Decide(Changed("typo", "none"), "no");
		Assert.Equal("draft-pr", run.Stage);

		var watching = DecideStep(Complete(run, new { pr = Pr }), "no");
		ContinuesInWatchPr(watching);
		Assert.Equal(WorkflowPhase.Done, _machine.ContinuedIn(watching.Run).Run.Phase);
	}

	[Fact]
	public void ACleanReviewGoesStraightToTheDraftAndAVisibleChangeIsRecorded() {
		var run = Decide(Changed("feature", "a new tab strip"), "yes");
		Assert.Equal(("review", "reviewed › review"), (run.Stage, run.Path()));
		Assert.Contains(Task, run.Kickoff!.Text, StringComparison.Ordinal);

		run = Decide(Complete(run, new { open = "1" }), "clean");
		Assert.Equal("draft-pr", run.Stage);
		Assert.Equal("video", Decide(Complete(run, new { pr = Pr }), "yes").Stage);
	}

	[Fact]
	public void ABugOrWarnGetsOneMoreFixAndOnlyOneStillOpenAfterThatAsksTheUser() {
		var run = Decide(Complete(Decide(Changed("bug fix", "none"), "yes"), new { open = "1" }), "fix");
		Assert.Equal("address", run.Stage);
		run = Decide(Complete(Complete(run, new { }), new { open = "1" }), "fix");
		Assert.Equal(("address", null), (run.Stage, run.Asked));

		var rechecked = Complete(Complete(run, new { }), new { open = "1" });
		var clean = Decide(rechecked, "clean");
		Assert.Equal(("draft-pr", null), (clean.Stage, clean.Asked));

		var open = Decide(rechecked, "fix");
		Assert.Equal(["clean", "fix"], open.Asked!.Choices);
		Assert.Equal("draft-pr", _machine.Answer(open, "clean", "").Run.Stage);
	}

	[Fact]
	public void AnUnsureRecheckTellsTheUserWhyWhichStageAsksAndWhereEachAnswerLeads() {
		var run = Decide(Complete(Decide(Changed("bug fix", "none"), "yes"), new { open = "1" }), "fix");
		var asked = _machine.Resolve(Complete(Complete(run, new { }), new { open = "none" }),
			new WorkflowDecisionResult.Answered("clean", 0.6), 0.7).Run;

		string text = asked.Kickoff!.Text;
		Assert.Contains("still open: \"none\"", text, StringComparison.Ordinal);
		Assert.Contains("from stage \"recheck\", inside \"reviewed\"", text, StringComparison.Ordinal);
		Assert.Contains("normally decides this itself, but the decision confidence 0.6 is below the required 0.7.", text, StringComparison.Ordinal);
		Assert.Contains("- clean (finishes \"reviewed\" and moves on): No bug or warn finding is still open.", text, StringComparison.Ordinal);
		Assert.Contains("- fix (goes to stage \"address\"): At least one bug or warn finding is still open.", text, StringComparison.Ordinal);
		Assert.Contains("Open with one line saying why the user is being asked", text, StringComparison.Ordinal);
	}

	[Fact]
	public void SpecDrivenAsksOnceForTheDesignThenBuildsEachTaskAndFixesFindingsBeforeTheDraft() {
		_machine = Machine("spec-driven");
		string design = _dir.WriteFile("documents/design.md", "why"), requirements = _dir.WriteFile("documents/requirements.md", "what");
		var run = Complete(Started(), new { });
		Assert.Equal("plan", run.Stage);

		run = Complete(run, new { design = new[] { design }, requirements = new[] { requirements }, tasks = new[] { "model", "view" }, visible = "none" });
		Assert.Equal(["approve", "revise", "rethink"], run.Asked!.Choices);
		string put = WorkflowStageBlock.PutToUser(run, Definition("spec-driven"), Environment());
		Assert.Contains("The workflow always asks the user this.\n- approve (goes to stage \"implement\")\n- revise (reopens this stage)\n", put, StringComparison.Ordinal);
		Assert.DoesNotContain("Open with one line", put, StringComparison.Ordinal);
		Assert.Contains("earlier stages' replies and findings can be folded out of view", put, StringComparison.Ordinal);
		run = _machine.Answer(run, "approve", "").Run;
		Assert.Equal("implement 1/2", run.Path());

		run = Complete(Complete(run, new { }), new { });
		Assert.Equal("review", run.Stage);
		run = Decide(Complete(run, new { open = "1" }), "fix");
		Assert.Equal("address", run.Stage);
		run = Complete(run, new { });
		Assert.Equal("recheck", run.Stage);
		run = Decide(Complete(run, new { open = "1" }), "clean");
		Assert.Equal(("draft-pr", null), (run.Stage, run.Asked));
		ContinuesInWatchPr(DecideStep(Complete(run, new { pr = Pr }), "no"));
	}
}
