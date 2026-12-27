using Weavie.Workflows;

namespace Weavie.Hosting;

// A session's workflow run keeps a row for itself and one per visit in the session's own conversation; see
// docs/specs/workflow-run-rail/requirements.md (R3).
public sealed partial class HostSession {
	private readonly WorkflowRailPublisher _workflowRail;

	private void WireWorkflowConversations() {
		Workflow.Changed += () => RetireWorkflowConversations(_workflowRail.PublishAsync());
		// A rewind or /clear cuts the conversation's rows but never the run.
		Agent.Session.HistoryCut += _ => _workflowRail.PublishAsync();
		_ = _workflowRail.PublishAsync();
	}

	// Notes each run as a change leaves it, so a run another replaced (a continuation) is still recorded as it ended. Recording
	// leaves the thread that raised Changed under the runner's lock, since it waits on the agent's, whose holder may wait on
	// the runner; the gate keeps records in order, each run recorded as it last stood.
	private sealed class WorkflowRailPublisher(HostSession session) {
		private readonly Lock _gate = new();
		private readonly List<WorkflowRun> _pending = [];

		public Task PublishAsync() {
			if (session.Workflow.Current is not { } run) return Task.CompletedTask;
			lock (_pending) {
				int at = _pending.FindIndex(noted => noted.Id == run.Id);
				if (at >= 0) _pending[at] = run;
				else _pending.Add(run);
			}
			return session.Background.Run(async _ => {
				await Task.Yield();
				lock (_gate) {
					WorkflowRun[] runs;
					lock (_pending) {
						runs = [.. _pending];
						_pending.Clear();
					}
					if (session.Agent.WorkflowRail is not { } rail) return;
					foreach (var noted in runs) rail.RecordWorkflow(noted);
				}
			});
		}
	}
}
