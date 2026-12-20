using System.Diagnostics;

namespace Weavie.Hosting.Desktop;

/// <summary>Owns the update decision from the start of a native quit through a clean shutdown.</summary>
internal sealed partial class DesktopApplicationQuit(DesktopUpdateCoordinator updates) {
	private readonly Lock _gate = new();
	private Attempt? _attempt;
	private bool _failed;
	private bool _finished;

	internal bool Begin() => Begin(restart: null);

	internal bool Begin(DesktopInstallOffer? restart) {
		lock (_gate) {
			if (_finished || _attempt is not null) {
				return false;
			}
			var (decision, lease) = updates.HoldQuitUpdate(restart);
			_attempt = new(decision) { ArchiveLease = lease };
			CancelPreparation();
			return true;
		}
	}

	internal void Cancel() {
		Attempt? old;
		lock (_gate) {
			old = _attempt;
			_attempt = null;
			CancelPreparation();
		}
		old?.Dispose();
	}

	internal void RecordFailure() {
		lock (_gate) {
			_failed = true;
		}
	}

	internal async Task<DesktopInstallDecision?> CompleteAfterAsync(Task shutdown) {
		using var attempt = await CompleteAttemptAsync(shutdown).ConfigureAwait(false);
		return attempt?.Decision;
	}

	private async Task<Attempt?> CompleteAttemptAsync(Task shutdown) {
		Attempt? attempt;
		Task retired;
		lock (_gate) {
			attempt = _attempt;
			retired = _retiredPreparation;
		}
		try {
			await Task.WhenAll(shutdown, retired).ConfigureAwait(false);
		} catch {
			RecordFailure();
			Cancel();
			throw;
		}
		bool failed;
		lock (_gate) {
			if (attempt is null || !ReferenceEquals(_attempt, attempt) || _finished) {
				return null;
			}
			_finished = true;
			_attempt = null;
			updates.ConsumeQuitConsent();
			failed = _failed;
		}
		if (failed) {
			attempt.Dispose();
			return null;
		}
		return attempt;
	}

	internal async Task InstallAfterCleanExitAsync(string executable, Task shutdown, Func<ProcessStartInfo, Process> launch,
		CancellationToken ct) {
		using var attempt = await CompleteAttemptAsync(shutdown).ConfigureAwait(false);
		if (attempt?.Decision is not { } decision) {
			return;
		}
		using var preparedOnQuit = attempt.Prepared is null ? await new DesktopReplacementPreparer().PrepareAsync(executable, updates.Installed, decision.Archive, ct)
			.ConfigureAwait(false) : null;
		var prepared = attempt.Prepared ?? preparedOnQuit!;
		await using var handoff = await DesktopInstallHandoff.StartAsync(prepared, launch, ct).ConfigureAwait(false);
		await handoff.CommitAsync(decision, ct).ConfigureAwait(false);
	}

	private sealed class Attempt(DesktopInstallDecision? decision) : IDisposable {
		internal DesktopInstallDecision? Decision { get; } = decision;
		internal DesktopPreparedReplacement? Prepared { get; init; }
		internal IDisposable? ArchiveLease { get; init; }
		public void Dispose() {
			ArchiveLease?.Dispose();
			Prepared?.Dispose();
		}
	}
}
