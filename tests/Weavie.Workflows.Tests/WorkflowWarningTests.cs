using System.Text.Json;
using Xunit;

namespace Weavie.Workflows.Tests;

public sealed class WorkflowWarningTests {
	private const string Flow = """
		id: evidence
		description: advisory evidence
		inputs: { directory: text?, docs: files? }
		stages:
		  - id: draft
		    run:
		      prompt: Write the evidence.
		    outputs: { document: files, video: files, note: text }
		    then:
		      ask: 'Review README.md?'
		      choices: { approve: { then: done, description: It is ready. }, revise: { then: draft, description: It needs work. } }
		""";

	private static WorkflowReadResult Read(string question) => WorkflowReader.Read(
		Flow.Replace("Review README.md?", question, StringComparison.Ordinal), "evidence");

	[Fact]
	public void BothFlagsArePositionedWarningsAndTheWorkflowRemainsRunnable() {
		using var dir = new TempDirectory("weavie-evidence-warnings");
		dir.WriteFile(".weavie/workflows/evidence.yaml", Flow);
		var catalog = TestWorkflows.Catalog(dir.Path, dir.Combine("personal"));
		var diagnostics = catalog.Validate("evidence");
		Assert.Equal(3, diagnostics.Count);
		Assert.All(diagnostics, diagnostic => {
			Assert.True(diagnostic.IsWarning);
			Assert.Equal("stages[0].then.ask", diagnostic.Path);
			Assert.Equal(10, diagnostic.Position.Line);
			Assert.Equal(7, diagnostic.Position.Column);
		});
		Assert.Contains(diagnostics, d => d.Message.Contains("path-like", StringComparison.Ordinal));
		Assert.Contains(diagnostics, d => d.Message.Contains("{{draft.document}}", StringComparison.Ordinal));
		Assert.Contains(diagnostics, d => d.Message.Contains("{{draft.video}}", StringComparison.Ordinal));
		var launch = catalog.Prepare("evidence", JsonDocument.Parse("{}").RootElement);
		var machine = TestWorkflows.Machine(launch.Definition, dir.Path);
		Assert.Equal(WorkflowPhase.Open, machine.Start(TestWorkflows.Start with { Inputs = launch.Inputs }).Run.Phase);
	}

	[Theory]
	[InlineData("README.md")]
	[InlineData(".gitignore")]
	[InlineData("docs/review.md")]
	[InlineData("docs/review")]
	[InlineData("docs\\review.md")]
	[InlineData("/tmp/review.md")]
	[InlineData("C:\\work\\review.md")]
	[InlineData("{{inputs.directory}}/requirements.md")]
	[InlineData("{{inputs.directory}}/{{draft.note}}")]
	[InlineData("{{draft.document}}/requirements.md")]
	[InlineData("{{draft.document}}.md")]
	[InlineData("{{inputs.docs}} and README.md")]
	public void LiteralAndComposedPathsFlagMissingContentEvenBesideAFileReference(string question) {
		var read = Read(question);
		Assert.NotNull(read.Definition);
		Assert.Single(read.Diagnostics, d => d.Message.Contains("path-like", StringComparison.Ordinal));
		Assert.All(read.Diagnostics, d => Assert.True(d.IsWarning));
	}

	[Theory]
	[InlineData("Does every criterion pass?")]
	[InlineData("Does version 1.2 meet 0.8 confidence?")]
	[InlineData("Is the score above 1/2?")]
	[InlineData("Are {{inputs.directory}} and {{draft.note}} complete?")]
	[InlineData("Review {{inputs.docs}} and {{draft.document}}?")]
	[InlineData("Review https://example.com/docs/README.md?")]
	[InlineData("Review [spec](HTTPS://example.com/docs/a(b).md) and <http://example.com/x.md>?")]
	[InlineData("Review https://{{inputs.directory}}/README.md?")]
	public void ValuesUrlsAndOrdinaryCriteriaDoNotLookLikeLocalPaths(string question) =>
		Assert.DoesNotContain(Read(question).Diagnostics, d => d.Message.Contains("path-like", StringComparison.Ordinal));

	private static IEnumerable<WorkflowDiagnostic> PollingWarnings(string prompt) =>
		WorkflowReader.Read(Flow.Replace("Write the evidence.", prompt, StringComparison.Ordinal), "evidence")
			.Diagnostics.Where(d => d.Message.Contains("armScript", StringComparison.Ordinal));

	[Theory]
	[InlineData("Follow the deployment, checking every 3 minutes.")]
	[InlineData("Check the job list every 30 seconds until it finishes.")]
	[InlineData("Check again every few hours.")]
	[InlineData("Schedule a wakeup to look at CI.")]
	[InlineData("Schedule your own wake-ups until it lands.")]
	[InlineData("Use ScheduleWakeup between checks.")]
	[InlineData("Run /loop on the deploy status.")]
	[InlineData("Poll the deploy every 5m.")]
	[InlineData("Check every three minutes.")]
	[InlineData("Do not stop checking every 3 minutes.")]
	[InlineData("Check every {{inputs.directory}} minutes.")]
	public void APromptThatChecksOnATimerIsFlaggedAtTheRunPrompt(string prompt) {
		var warning = Assert.Single(PollingWarnings(prompt));
		Assert.True(warning.IsWarning);
		Assert.Equal("stages[0].run.prompt", warning.Path);
		Assert.Contains("listLibraryScripts", warning.Message, StringComparison.Ordinal);
	}

	[Theory]
	[InlineData("Write the evidence.")]
	[InlineData("Check every file you changed.")]
	[InlineData("Arm a script that wakes you when the deployment finishes.")]
	[InlineData("Arm a script that checks CI every 2 minutes and wakes you on failure.")]
	[InlineData("Don't schedule wakeups; arm a script instead.")]
	[InlineData("Review every second commit and every minute detail.")]
	[InlineData("Read src/loop.ts first.")]
	[InlineData("Arm the watch-pr library entry, which checks every 2 minutes.")]
	[InlineData("Use the deploy-watch entry from listLibraryScripts; it polls every 30 seconds.")]
	[InlineData("Do not use scheduled wakeups.")]
	[InlineData("Never check every 5 minutes yourself.")]
	public void APromptWithoutTimerChecksIsNotFlagged(string prompt) => Assert.Empty(PollingWarnings(prompt));

	[Fact]
	public void EachCurrentFileOutputMustBeReferencedButOtherOutputsAndQuestionsAreExcluded() {
		Assert.Empty(Read("Review {{draft.document}} {{draft.video}}?").Diagnostics);
		var onlyVideo = Assert.Single(Read("Review {{draft.document}} twice {{draft.document}}?").Diagnostics);
		Assert.Contains("{{draft.video}}", onlyVideo.Message);
		var read = WorkflowReader.Read(Flow.Replace("    then:", "    if: 'Ready {{inputs.docs}}?'\n    then:", StringComparison.Ordinal)
			.Replace("Review README.md?", "Review {{draft.document}} {{draft.video}}?", StringComparison.Ordinal), "evidence");
		Assert.Empty(read.Diagnostics);
	}

	[Fact]
	public void AModelChoiceThatIsNeitherDescribedNorYesOrNoIsFlaggedAtItsLabel() {
		const string described = "approve: { then: done, description: It is ready. }";
		static string Choices(string choices) => Flow.Replace("Review README.md?", "Review {{draft.document}} {{draft.video}}?", StringComparison.Ordinal)
			.Replace(described, choices, StringComparison.Ordinal);
		var warning = Assert.Single(WorkflowReader.Read(Choices("approve: done"), "evidence").Diagnostics);
		Assert.True(warning.IsWarning);
		Assert.Equal("stages[0].then.choices.approve", warning.Path);
		Assert.Contains("\"approve\" has no description", warning.Message, StringComparison.Ordinal);
		var nested = WorkflowReader.Read("""
			id: nested
			description: a described choice nested in a group
			stages:
			  - id: group
			    stages:
			      - id: check
			        run: { prompt: Check it. }
			        outputs: { note: text }
			        then:
			          ask: Is it ready?
			          choices:
			            approve: { then: done }
			            revise: { then: check, description: It needs work. }
			""", "nested");
		var inner = Assert.Single(nested.Diagnostics);
		Assert.Equal(("stages[0].stages[0].then.choices.approve", 12), (inner.Path, inner.Position.Line));
		Assert.Empty(WorkflowReader.Read(Choices("yes: done").Replace("revise: {", "no: {", StringComparison.Ordinal), "evidence").Diagnostics);
		Assert.Empty(WorkflowReader.Read(Choices("approve: done").Replace("    then:", "    then:\n      by: user", StringComparison.Ordinal), "evidence").Diagnostics);
	}

	[Fact]
	public void UserQuestionsReceiveNeitherEvidenceFlag() {
		var read = WorkflowReader.Read(Flow.Replace("    then:", "    if: { ask: 'Read missing.md?', by: user }\n    then:\n      by: user", StringComparison.Ordinal), "evidence");
		Assert.NotNull(read.Definition);
		Assert.Empty(read.Diagnostics);
	}

	[Theory]
	[InlineData("    if: 'Read docs/review.md?'", "stages[0].if", 5)]
	[InlineData("    if:\n      ask: 'Read docs/review.md?'", "stages[0].if.ask", 6)]
	public void IfWarningsPointToTheQuestionInEitherForm(string condition, string path, int line) {
		var read = WorkflowReader.Read($"id: evidence\ndescription: d\nstages:\n  - id: draft\n{condition}\n    run: {{ prompt: p }}", "evidence");
		var warning = Assert.Single(read.Diagnostics, d => d.Message.Contains("path-like", StringComparison.Ordinal));
		Assert.Equal(path, warning.Path);
		Assert.Equal(line, warning.Position.Line);
	}

	[Fact]
	public void IntentionalPathLikeProseMayBeFlaggedWithoutInvalidatingIt() {
		var read = Read("Is every response yes/no?");
		Assert.NotNull(read.Definition);
		Assert.Contains(read.Diagnostics, d => d.Message.Contains("path-like", StringComparison.Ordinal));
		Assert.All(read.Diagnostics, d => Assert.True(d.IsWarning));
	}

	[Theory]
	[InlineData("choices:", "unknown:")]
	[InlineData("then: done", "then: missing-stage")]
	[InlineData("Review README.md?", "Review {{draft.missing}}?")]
	public void StructuralAndReferenceErrorsRemainBlocking(string before, string after) {
		var read = WorkflowReader.Read(Flow.Replace(before, after, StringComparison.Ordinal), "evidence");
		Assert.Null(read.Definition);
		Assert.Contains(read.Diagnostics, d => !d.IsWarning);
	}
}
