using System.Diagnostics;

namespace Weavie.Hosting.Desktop;

/// <summary>Owns the update decision from the start of a native quit through a clean shutdown.</summary>
internal sealed class DesktopApplicationQuit(DesktopUpdateCoordinator updates) {
	private readonly Lock _gate = new();
	private Attempt? _attempt;
	private bool _failed;
	private bool _finished;

	internal void AttachRestart(IUiDispatcher ui, Action quit) => AttachRestart(ui, quit, Environment.ProcessPath
		?? throw new IOException("The running desktop executable could not be located."));

	internal void AttachRestart(IUiDispatcher ui, Action quit, string executable) {
		updates.RestartRequested += request => ui.Post(() => {
			if (!request.IsCurrent()) {
				return;
			}
			bool began = false;
			try {
				DesktopReplacementPreparer.CheckDestination(executable, updates.Installed);
				updates.SetInstallRecovery(request.Offer, recovery: null);
				if (!request.Work.Matches(updates.RestartRisks.CaptureLocal())) {
					request.Reject(new("Work changed. Review the current work before restarting.", ReviewAgain: true));
					return;
				}
				began = Begin(request.Offer);
				if (began) {
					quit();
				}
			} catch (DesktopInstallBlockedException ex) when (!began) {
				bool showRecovery = updates.SetInstallRecovery(request.Offer, ex.Recovery);
				request.Reject(new(ex.Message, ReviewAgain: false) { ShowRecovery = showRecovery });
			} catch (Exception ex) {
				if (began) {
					Cancel();
				}
				request.Reject(new(ex.Message, ReviewAgain: false));
			}
		});
	}

	internal bool Begin() => Begin(restart: null);

	internal bool Begin(DesktopInstallOffer? restart) {
		lock (_gate) {
			if (_finished || _attempt is not null) {
				return false;
			}
			_attempt = new(updates.CaptureQuitUpdate(restart));
			return true;
		}
	}

	internal void Cancel() {
		lock (_gate) {
			_attempt = null;
		}
	}

	internal void RecordFailure() {
		lock (_gate) {
			_failed = true;
		}
	}

	internal async Task<DesktopInstallDecision?> CompleteAfterAsync(Task shutdown) {
		Attempt? attempt;
		lock (_gate) {
			attempt = _attempt;
		}
		try {
			await shutdown.ConfigureAwait(false);
		} catch {
			RecordFailure();
			throw;
		}
		lock (_gate) {
			if (attempt is null || !ReferenceEquals(_attempt, attempt) || _finished) {
				return null;
			}
			_finished = true;
			_attempt = null;
			updates.ConsumeQuitConsent();
			return _failed ? null : attempt.Decision;
		}
	}

	internal async Task InstallAfterCleanExitAsync(string executable, Task shutdown, Func<ProcessStartInfo, Process> launch,
		CancellationToken ct) {
		if (await CompleteAfterAsync(shutdown).ConfigureAwait(false) is not { } decision) {
			return;
		}
		using var prepared = await new DesktopReplacementPreparer().PrepareAsync(executable, updates.Installed, decision.Archive, ct)
			.ConfigureAwait(false);
		await using var handoff = await DesktopInstallHandoff.StartAsync(prepared, launch, ct).ConfigureAwait(false);
		await handoff.CommitAsync(decision, ct).ConfigureAwait(false);
	}

	private sealed record Attempt(DesktopInstallDecision? Decision);
}
