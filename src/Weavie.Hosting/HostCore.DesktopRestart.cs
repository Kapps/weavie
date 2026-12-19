using Weavie.Core.Sessions;
using Weavie.Hosting.Desktop;

namespace Weavie.Hosting;

public sealed partial class HostCore {
	private DesktopRestartRisk[] ReadDesktopRestartRisks() {
		lock (_startGate) {
			if (_startTask is not { IsCompletedSuccessfully: true } || _disposeTask is not null) {
				throw new InvalidOperationException($"The “{WorkspaceLabel}” window is opening or closing. Review its work again before restarting.");
			}
		}
		string workspace = WorkspaceLabel;
		var risks = new List<DesktopRestartRisk>();
		foreach (var session in LoadedSessions()) {
			string label = SlotLabelFor(session);
			var (status, revision) = session.Status.Snapshot();
			string? reason = status switch {
				SessionStatus.Starting => "Agent is starting",
				SessionStatus.Working => "Agent is working",
				SessionStatus.NeedsInput => "Agent is waiting for your input",
				SessionStatus.Waiting => "Agent has a pending task or scheduled turn",
				_ => null,
			};
			if (reason is not null) {
				Add("agent", reason, revision);
			}
			foreach (var script in session.Scripts.Snapshot().Where(script => script.Live)) {
				Add($"script:{script.Id}", $"Armed script “{script.Name}” is scheduled or running", 0);
			}
			if (session.Agent.AuthenticationTerminal is { Active: true }) {
				Add("authentication", "Agent sign-in terminal is open", 0);
			}
			if (session.Claude is { IsRunning: true, HasForegroundJob: var agentJob }) {
				Add("agent-terminal", agentJob ? "Agent terminal has a foreground job" : "Agent terminal is open", 0);
			}
			var shells = session.Shells.Items;
			for (int i = 0; i < shells.Count; i++) {
				var shell = shells[i];
				string activity = shell.Controller.HasForegroundJob ? "has a foreground job" : "is open";
				Add($"shell:{shell.Id}", $"Terminal {i + 1} {activity}", 0);
			}

			void Add(string workId, string reason, long revision) =>
				risks.Add(new(session.Address, workId, revision, new(workspace, label, reason)));
		}
		return [.. risks];
	}
}
