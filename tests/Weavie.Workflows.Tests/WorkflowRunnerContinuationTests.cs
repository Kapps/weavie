using Xunit;

namespace Weavie.Workflows.Tests;

public sealed partial class WorkflowRunnerTests {
	private const string Pr = "https://github.com/o/r/pull/1";

	private const string TaskFlow = """
		id: task
		description: d
		stages:
		  - id: change
		    run: { prompt: change it }
		    outputs: { pr: pr }
		    then:
		      ask: Ship it?
		      by: user
		      choices: { ship: watch, stop: done }
		  - id: watch
		    workflow: { id: watch, args: { pr: "{{change.pr}}" } }
		""";

	private const string Watch = "id: watch\ndescription: d\ninputs: { pr: pr }\nstages:\n  - id: w\n    run: { prompt: \"watch {{inputs.pr}}\" }\n";

	private WorkflowRunner Continuing(List<WorkflowRun> seen) {
		_dir.WriteFile("worktree/.weavie/workflows/task.yaml", TaskFlow);
		_dir.WriteFile("worktree/.weavie/workflows/watch.yaml", Watch);
		var runner = Runner();
		runner.Changed += () => seen.Add(runner.Current!);
		return runner;
	}

	private static void Ship(WorkflowRunner runner, string feedback) {
		runner.CompleteStage(Json($$"""{"pr":"{{Pr}}"}"""), "changed");
		runner.Answer(runner.Current!.Id, runner.Current.Asked!.Id, "ship", feedback);
	}

	[Fact]
	public async Task AContinuationEndsTheRunAndStartsTheNamedWorkflowWithItsDocumentsAndFeedback() {
		List<WorkflowRun> seen = [];
		using var runner = Continuing(seen);
		var first = runner.Start("task", Json("{}"));
		Ship(runner, "keep it small");
		await WaitFor(() => runner.Current!.WorkflowId == "watch");

		var second = runner.Current!;
		Assert.NotEqual(first.Id, second.Id);
		Assert.Equal((first.DocumentsDirectory, WorkflowPhase.Open, "w"), (second.DocumentsDirectory, second.Phase, second.Stage));
		Assert.Equal(Pr, second.Inputs["pr"].Text);
		Assert.Contains("keep it small", _port.Kickoffs[^1], StringComparison.Ordinal);
		Assert.EndsWith($"watch {Pr}", _port.Kickoffs[^1], StringComparison.Ordinal);
		var ended = seen.Last(run => run.Id == first.Id);
		Assert.Equal(WorkflowPhase.Done, ended.Phase);
		Assert.Equal("continued in watch", ended.Visits[^1].Summary);
		Assert.Empty(_port.Notices);
		Assert.Equal(second.Id, WorkflowRunDocument.Read(_store.Text)!.Id);
	}

	[Fact]
	public async Task TheContinuedInRunKeepsThePromptButNeverShowsItAsTheSessionsOpeningPrompt() {
		using var runner = Continuing([]);
		runner.Start(runner.Prepare("task", Json("{}"), null, new WorkflowStartPrompt("ship the tab strip", []) { OpensSession = true }));
		Ship(runner, "");
		await WaitFor(() => runner.Current!.WorkflowId == "watch");
		Assert.Equal(("ship the tab strip", false), (runner.Current!.Prompt.Text, runner.Current.Prompt.OpensSession));
	}

	[Fact]
	public async Task AContinuationWhoseSaveFailsPausesInMemoryAndResumeContinuesOnceStorageWorks() {
		using var runner = Continuing([]);
		runner.Start("task", Json("{}"));
		_store.FailWhen = run => run?.WorkflowId == "watch";
		Ship(runner, "");
		await WaitFor(() => runner.Current!.Phase == WorkflowPhase.Paused);
		Assert.Equal(("task", "watch"), (runner.Current!.WorkflowId, runner.Current.Stage));
		Assert.Contains("Could not save workflow progress: storage unavailable", Assert.Single(_port.Notices), StringComparison.Ordinal);

		_store.FailWhen = _ => false;
		runner.Resume(runner.Current.Id);
		await WaitFor(() => runner.Current!.WorkflowId == "watch");
		Assert.Equal("watch", WorkflowRunDocument.Read(_store.Text)!.WorkflowId);
	}

	[Fact]
	public async Task WhileAContinuationIsPreparedTheStageBlockSaysToWaitAndAJumpAwayDropsIt() {
		using var runner = Continuing([]);
		var first = runner.Start("task", Json("{}"));
		_port.RefusalStarted = new();
		_port.Release = new();
		Ship(runner, "");
		await _port.RefusalStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
		Assert.Contains("continuing the run in workflow \"watch\"; wait for its next message", runner.StageBlock(), StringComparison.Ordinal);

		runner.Jump(first.Id, "change");
		_port.Release.SetResult();
		await Task.Delay(100);
		Assert.Equal((first.Id, "change", WorkflowPhase.Open), (runner.Current!.Id, runner.Current.Stage, runner.Current.Phase));

		_port.RefusalStarted = null;
		_port.Release = null;
		runner.Jump(first.Id, "watch");
		await WaitFor(() => runner.Current!.WorkflowId == "watch");
	}

	[Fact]
	public async Task AContinuationThatCantStartPausesAtItsStageAndResumeContinuesIn() {
		using var runner = Continuing([]);
		runner.Start("task", Json("{}"));
		File.Delete(_dir.Combine("worktree/.weavie/workflows/watch.yaml"));
		Ship(runner, "");
		await WaitFor(() => runner.Current!.Phase == WorkflowPhase.Paused);
		Assert.Equal(("task", "watch"), (runner.Current!.WorkflowId, runner.Current.Stage));
		Assert.Contains("Couldn't continue in workflow watch: No workflow \"watch\" exists", runner.Current.PausedReason, StringComparison.Ordinal);

		_dir.WriteFile("worktree/.weavie/workflows/watch.yaml", Watch);
		_port.Refuses = "this session can't";
		runner.Resume(runner.Current.Id);
		await WaitFor(() => runner.Current!.PausedReason?.Contains("this session can't", StringComparison.Ordinal) == true);

		_port.Refuses = null;
		runner.Resume(runner.Current!.Id);
		await WaitFor(() => runner.Current!.WorkflowId == "watch");
	}

	[Fact]
	public async Task AContinuationInFlightWhenTheSessionStoppedIsMadeOnReload() {
		using (var runner = Continuing([])) {
			runner.Start("task", Json("{}"));
			_port.Refuses = "not yet";
			Ship(runner, "");
			await WaitFor(() => runner.Current!.Phase == WorkflowPhase.Paused);
		}
		var paused = WorkflowRunDocument.Read(_store.Text)!;
		_store.Save(paused with {
			Phase = WorkflowPhase.Open,
			PausedReason = null,
			Visits = [.. paused.Visits.Select(v => v.State == WorkflowVisitState.Paused ? v with { State = WorkflowVisitState.Running, Reason = "" } : v)],
		});
		_port.Refuses = null;
		using var reloaded = Runner();
		Assert.Null(reloaded.CaptureStageCall());
		await WaitFor(() => reloaded.Current!.WorkflowId == "watch");
	}

	[Fact]
	public async Task ACancelWhileAContinuationIsPreparedDropsIt() {
		using var runner = Continuing([]);
		var first = runner.Start("task", Json("{}"));
		_port.RefusalStarted = new();
		_port.Release = new();
		Ship(runner, "");
		await _port.RefusalStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
		runner.Cancel(first.Id);
		_port.Release.SetResult();
		await Task.Delay(100);
		Assert.Equal((first.Id, WorkflowPhase.Cancelled), (runner.Current!.Id, runner.Current.Phase));
	}
}
