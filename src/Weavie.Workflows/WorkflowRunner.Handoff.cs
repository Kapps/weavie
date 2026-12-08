namespace Weavie.Workflows;

public sealed partial class WorkflowRunner {
	// Prepares the named workflow outside the lock, as a start does, then lands only while the handoff stage's visit is
	// still the one open: a cancel, jump, or newer handoff in between drops it.
	private void HandOff(WorkflowRun run, WorkflowEffect.HandOff handoff) {
		int visit = OpenVisit(run);
		_ = Task.Run(() => {
			WorkflowLaunch? launch = null;
			string? refusal;
			try {
				launch = _catalog.PrepareHandoff(handoff.Workflow, handoff.Inputs, run.DocumentsDirectory, run.Prompt, _roles);
				refusal = _port.Refusal(launch);
			} catch (Exception ex) {
				refusal = ex.Message;
			}
			lock (_gate) {
				if (_closed || _run is not { Phase: WorkflowPhase.Open } live || live.Id != run.Id || OpenVisit(live) != visit) return;
				if (refusal is not null) {
					Apply(Transitions().Halt(live, $"Couldn't hand off to workflow {handoff.Workflow}: {refusal}"));
					return;
				}
				var definition = _definition;
				try {
					Apply(Transitions().HandedOff(live));
					// The prompt opened the session for the first run only, so the new run's block shows it no second time.
					StartLocked(launch!, NewRunId(), live.DocumentsDirectory, live.Prompt with { OpensSession = false }, live.PromptImagesSent, handoff.Note);
				} catch (Exception ex) when (ex is WorkflowException or IOException or UnauthorizedAccessException) {
					_definition = definition;
					PauseUnsaved(live, ex, "The saved run may already show the handoff as done.");
				}
			}
		});
	}

	private static int OpenVisit(WorkflowRun run) =>
		run.Visits.LastOrDefault(v => v.Stage == run.Stage && v.Kind == WorkflowVisitKind.Work && v.State == WorkflowVisitState.Running)?.Id ?? 0;
}
