namespace Weavie.Hosting;

// A session's workflow run keeps a row for itself and one per visit in the session's own conversation; see
// docs/specs/workflow-run-rail/requirements.md (R3).
public sealed partial class HostCore {
	// Records each row the run's state changed, as on load nothing has. The runner raises Changed under its lock, and
	// recording waits for the agent's turn lock, whose holder may wait for the runner; so it first leaves the raising
	// thread. The gate keeps records in order, each reading the run as it stands once its turn comes.
	private static void PublishRail(HostSession session, Lock gate) => _ = session.Background.Run(async _ => {
		await Task.Yield();
		lock (gate) {
			if (session.Agent.WorkflowRail is { } rail && session.Workflow.Current is { } run) rail.RecordWorkflow(run);
		}
	});
}
