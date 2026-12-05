namespace Weavie.Hosting;

// A session's workflow run keeps a row for itself and one per visit in the session's own conversation; see
// docs/specs/workflow-run-rail/requirements.md (R3).
public sealed partial class HostCore {
	// Leaves the thread that raised Changed under the runner's lock, since recording waits on the agent's, whose holder may
	// wait on the runner; the gate keeps records in order, each reading the run as it then stands.
	private static void PublishRail(HostSession session, Lock gate) => _ = session.Background.Run(async _ => {
		await Task.Yield();
		lock (gate) {
			if (session.Agent.WorkflowRail is { } rail && session.Workflow.Current is { } run) rail.RecordWorkflow(run);
		}
	});
}
