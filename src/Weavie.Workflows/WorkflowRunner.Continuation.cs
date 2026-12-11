namespace Weavie.Workflows;

public sealed partial class WorkflowRunner {
	// Prepares the named workflow outside the lock, as a start does, then lands only while the continuation stage's visit is
	// still the one open: a cancel, jump, or newer continuation in between drops it.
	private void ContinueIn(WorkflowRun run, WorkflowEffect.ContinueIn continuation) {
		int visit = OpenVisit(run);
		_ = Task.Run(() => {
			WorkflowLaunch? launch = null;
			string? refusal;
			try {
				launch = _catalog.PrepareContinuation(continuation.Workflow, continuation.Inputs, run.DocumentsDirectory, run.Prompt, _roles);
				refusal = _port.Refusal(launch);
			} catch (Exception ex) {
				refusal = ex.Message;
			}
			lock (_gate) {
				if (_closed || _run is not { Phase: WorkflowPhase.Open } live || live.Id != run.Id || OpenVisit(live) != visit) return;
				if (refusal is not null) {
					Apply(Transitions().Halt(live, $"Couldn't continue in workflow {continuation.Workflow}: {refusal}"));
					return;
				}
				var definition = _definition;
				try {
					Apply(Transitions().ContinuedIn(live));
					// The prompt opened the session for the first run only, so the new run's block shows it no second time.
					StartLocked(launch!, NewRunId(), live.DocumentsDirectory, live.Prompt with { OpensSession = false }, live.PromptImagesSent, continuation.Note);
				} catch (Exception ex) when (ex is WorkflowException or IOException or UnauthorizedAccessException) {
					_definition = definition;
					PauseUnsaved(live, ex, "The saved run may already show the continuation as done.");
				}
			}
		});
	}

	private static int OpenVisit(WorkflowRun run) =>
		run.Visits.LastOrDefault(v => v.Stage == run.Stage && v.Kind == WorkflowVisitKind.Work && v.State == WorkflowVisitState.Running)?.Id ?? 0;
}
