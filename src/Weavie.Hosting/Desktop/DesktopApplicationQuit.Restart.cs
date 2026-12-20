namespace Weavie.Hosting.Desktop;

internal sealed partial class DesktopApplicationQuit {
	private Preparation? _preparation;
	private Task _retiredPreparation = Task.CompletedTask;

	internal void AttachRestart(IUiDispatcher ui, Action quit) => AttachRestart(ui, quit, Environment.ProcessPath
		?? throw new IOException("The running desktop executable could not be located."));

	internal void AttachRestart(IUiDispatcher ui, Action quit, string executable) =>
		updates.RestartRequested += request => ui.Post(() => StartPreparation(request, new RestartHost(ui, quit, executable)));

	private void StartPreparation(DesktopConfirmedRestart request, RestartHost host) {
		if (!request.IsCurrent() || !ReviewStillMatches(request)) {
			return;
		}
		lock (_gate) {
			if (_finished || _attempt is not null || _preparation is not null) {
				return;
			}
			var preparation = new Preparation();
			_preparation = preparation;
			preparation.Finished = Task.Run(() => PrepareRestartAsync(request, host, preparation));
		}
	}

	private async Task PrepareRestartAsync(DesktopConfirmedRestart request, RestartHost host, Preparation preparation) {
		var token = preparation.Stop.Token;
		DesktopPreparedReplacement? prepared = null;
		Exception? failure = null;
		try {
			var (decision, lease) = updates.HoldQuitUpdate(request.Offer);
			using var archiveLease = lease;
			prepared = await new DesktopReplacementPreparer().PrepareAsync(host.Executable, updates.Installed, decision!.Archive, token)
				.ConfigureAwait(false);
			await host.Ui.InvokeAsync(() => {
				if (!request.IsCurrent() || !ReviewStillMatches(request)) {
					return Task.CompletedTask;
				}
				lock (_gate) {
					if (!ReferenceEquals(_preparation, preparation)) {
						return Task.CompletedTask;
					}
					var latest = updates.CaptureQuitUpdate(request.Offer)!;
					if (!prepared!.Matches(latest)) {
						throw new InvalidOperationException("The ready desktop update changed. Review the current offer before installing.");
					}
					_attempt = new(latest) { Prepared = prepared };
					prepared = null;
					_preparation = null;
				}
				try {
					updates.SetInstallRecovery(request.Offer, recovery: null);
					host.Quit();
				} catch {
					Cancel();
					throw;
				}
				return Task.CompletedTask;
			}, token).ConfigureAwait(false);
		} catch (OperationCanceledException) when (token.IsCancellationRequested) {
			// Normal quit already owns the shutdown.
		} catch (Exception error) {
			failure = error;
		} finally {
			try {
				prepared?.Dispose();
			} catch (Exception error) when (!token.IsCancellationRequested && error is IOException or UnauthorizedAccessException) {
				failure = error;
			} finally {
				lock (_gate) {
					if (ReferenceEquals(_preparation, preparation)) {
						_preparation = null;
					}
					preparation.Stop.Dispose();
				}
			}
		}
		if (failure is { } rejected) {
			host.Ui.Post(() => {
				if (!token.IsCancellationRequested && request.IsCurrent()) {
					bool showRecovery = rejected is DesktopInstallBlockedException blocked && updates.SetInstallRecovery(request.Offer, blocked.Recovery);
					request.Reject(new(rejected.Message, ReviewAgain: false) { ShowRecovery = showRecovery });
				}
			});
		}
	}

	private bool ReviewStillMatches(DesktopConfirmedRestart request) {
		try {
			if (request.Work.Matches(updates.RestartRisks.CaptureLocal())) {
				return true;
			}
			request.Reject(new("Work changed. Review the current work before restarting.", ReviewAgain: true));
		} catch (InvalidOperationException error) {
			request.Reject(new(error.Message, ReviewAgain: true));
		}
		return false;
	}

	private void CancelPreparation() {
		if (_preparation is { } preparation) {
			_preparation = null;
			preparation.Stop.Cancel();
			_retiredPreparation = Task.WhenAll(_retiredPreparation, preparation.Finished);
		}
	}

	private sealed class Preparation {
		internal CancellationTokenSource Stop { get; } = new();
		internal Task Finished { get; set; } = Task.CompletedTask;
	}

	private sealed record RestartHost(IUiDispatcher Ui, Action Quit, string Executable);
}
