using System.Text.Json;
using Weavie.Core.Commands;
using Weavie.Core.Sessions;
using Weavie.Core.Worktrees;
using Weavie.Hosting.Desktop.Updates;
using Weavie.Hosting.Messaging;

namespace Weavie.Hosting;

// The update drain waits for safe sessions, quiet shells, and recent input, then freezes input and exits; a
// manual drain waits for the user's restart-now alone. It has no timeout. See docs/specs/runner-auto-update.md.
public sealed partial class HostCore {
	// Shell foreground jobs and elapsed input grace emit no event, so a pending drain re-samples them
	// on this cadence; session status changes re-evaluate immediately via WireSession.
	private static readonly TimeSpan DrainTickInterval = TimeSpan.FromSeconds(2);
	internal static readonly TimeSpan RecentInputGrace = TimeSpan.FromMinutes(2);

	private const string RecentInput = "recent-input";

	private readonly object _drainGate = new();
	private readonly Dictionary<string, long> _lastInputTimestamps = new(StringComparer.Ordinal);
	private Action? _drainExit; // non-null while a drain is in progress
	private CancellationTokenSource? _drainTick;
	private bool _drainCommitted;
	private bool _drainManual;
	private string? _lastDrainPendingJson;
	// The authoritative input stop the page's "Updating…" overlay surfaces.
	private volatile bool _drainInputFrozen;

	/// <summary>Whether an update drain is in progress (waiting for quiet, or already committed).</summary>
	public bool Draining {
		get {
			lock (_drainGate) {
				return _drainExit is not null;
			}
		}
	}

	/// <summary>
	/// Begins draining for an update restart: the core keeps serving normally, pushes the holds to the
	/// page, and calls <paramref name="exit"/> (once) at the first safe, input-quiet moment, or when
	/// <paramref name="manual"/>, only on the user's restart-now. A second call while draining is the same
	/// drain (the staged build only got newer) and changes only whether it is manual.
	/// </summary>
	public void BeginDrain(Action exit, bool manual) {
		ArgumentNullException.ThrowIfNull(exit);
		lock (_drainGate) {
			_drainManual = manual;
			if (_drainExit is not null) {
				return;
			}

			_drainExit = exit;
			var tick = new CancellationTokenSource();
			_drainTick = tick;
			_ = Task.Run(() => DrainTickLoopAsync(tick.Token));
		}

		Log("[weavie] update drain started");
		EvaluateDrain();
	}

	/// <summary>
	/// The user's explicit restart-now: skips the gate and restarts immediately — never taken automatically.
	/// Refuses, naming the work a restart would end, until <paramref name="interrupt"/> consents to ending it.
	/// Fails when no update restart is pending.
	/// </summary>
	public CommandResult RestartNowForUpdate(bool interrupt) {
		Action exit;
		lock (_drainGate) {
			if (_drainExit is not { } pendingExit) {
				return CommandResult.Failure("No update is pending, so there's nothing to restart into.");
			}

			if (_drainCommitted) {
				return CommandResult.Success("Already restarting for the update.");
			}

			var interrupted = DrainHolds(_time.GetTimestamp()).Where(hold => hold.Reason != RecentInput).ToList();
			if (!interrupt && interrupted.Count > 0) {
				return CommandResult.Failure(
					$"Restarting now ends work in {string.Join(", ", interrupted.Select(hold => hold.Session).Distinct())}. Pass interrupt: true to restart anyway.",
					JsonSerializer.Serialize(Pending(interrupted), WireJson.Default.DrainPending));
			}

			_drainInputFrozen = true;
			_drainCommitted = true;
			exit = pendingExit;
		}

		CommitDrainRestart(exit);
		return CommandResult.Success("Restarting now to apply the update.");
	}

	/// <summary>Re-pushes the current drain state (the page just [re]connected mid-drain); no-op otherwise.</summary>
	private void PushDrainStateToWeb() {
		string? pending;
		bool committed;
		lock (_drainGate) {
			if (_drainExit is null) {
				return;
			}

			pending = _lastDrainPendingJson;
			committed = _drainCommitted;
		}

		if (committed) {
			_messages.Host.Feature("updates").Publish("restarting", WireJson.Default.EmptyPayload, EmptyPayload.Value);
		} else if (pending is not null) {
			_messages.Host.Feature("updates").PublishJson("pending", pending);
		}
	}

	/// <summary>
	/// Re-checks the gate: still busy/recently active → push the holds; safe and quiet → commit. The freeze
	/// and input admission share <see cref="_drainGate"/>: either commit wins and rejects input, or input wins
	/// and renews the hold.
	/// </summary>
	private void EvaluateDrain() {
		Action? exit = null;
		lock (_drainGate) {
			if (_drainExit is null || _drainCommitted) {
				return;
			}

			long now = _time.GetTimestamp();
			var holds = DrainHolds(now);
			if (holds.Count == 0 && !_drainManual) {
				_drainInputFrozen = true;
				holds = DrainHolds(now);
				if (holds.Count == 0) {
					_drainCommitted = true;
					exit = _drainExit;
				} else {
					_drainInputFrozen = false;
				}
			}

			if (exit is null) {
				PushDrainPendingLocked(holds);
				return;
			}
		}

		CommitDrainRestart(exit);
	}

	/// <summary>What restarting this device's Weavie would end in this window: the drain's holds, and any open terminal.</summary>
	internal IReadOnlyList<RestartRisk> RestartRisks() {
		lock (_drainGate) {
			var holds = DrainHolds(_time.GetTimestamp()).Where(hold => hold.Reason is not (RecentInput or "shell-job"));
			var terminals = LoadedSessions()
				.Where(session => session.Shells.Items.Any(shell => shell.Controller.IsRunning))
				.Select(session => (Session: SlotLabelFor(session), Reason: session.Shells.HasForegroundJob ? "shell-job" : "terminal"));
			return [.. holds.Concat(terminals).Select(risk => new RestartRisk(Workspace.Label, risk.Session, risk.Reason))];
		}
	}

	/// <summary>Every session condition currently holding the automatic update.</summary>
	private List<(string Session, string Reason)> DrainHolds(long now) {
		var holds = new List<(string, string)>();
		foreach (var session in LoadedSessions()) {
			string label = SlotLabelFor(session);
			switch (session.Status.Status) {
				case SessionStatus.Working:
					holds.Add((label, "working"));
					break;
				case SessionStatus.NeedsInput:
					holds.Add((label, "needs-input"));
					break;
				// Idle to the eye, but a wakeup, background task or workflow turn is pending — restarting would kill it.
				case SessionStatus.Waiting:
					holds.Add((label, "waiting-on-task"));
					break;
				default:
					break;
			}

			if (session.Shells.HasForegroundJob) {
				holds.Add((label, "shell-job"));
			}

			if (_lastInputTimestamps.TryGetValue(session.SlotId, out long lastInput)
				&& _time.GetElapsedTime(lastInput, now) < RecentInputGrace) {
				holds.Add((label, RecentInput));
			}
		}

		// Restarting would end the command for good: setup runs once per worktree, teardown once per delete.
		foreach (var run in _worktreeCommands.Running) {
			string label = _sessions?.Find(SessionSlot.IdFor(run.WorktreePath))?.Label ?? WorktreeLabel(run.WorktreePath);
			holds.Add((label, run.Phase == WorktreeCommandPhase.Setup ? "worktree-setup" : "worktree-teardown"));
		}

		return holds;
	}

	/// <summary>The rail label for <paramref name="session"/> (what the user sees), falling back to its slot.</summary>
	private string SlotLabelFor(HostSession session) => SlotFor(session)?.Label ?? session.SlotId;

	// Pushes the pending holds, deduped: status churn re-evaluates often and identical pushes are noise.
	private void PushDrainPendingLocked(List<(string Session, string Reason)> holds) {
		string json = JsonSerializer.Serialize(Pending(holds), WireJson.Default.DrainPending);
		if (json == _lastDrainPendingJson) {
			return;
		}

		_lastDrainPendingJson = json;
		_messages.Host.Feature("updates").PublishJson("pending", json);
	}

	private DrainPending Pending(List<(string Session, string Reason)> holds) =>
		new([.. holds.Select(h => new DrainHold(h.Session, h.Reason))], _drainManual);

	// Only the admit-or-reject decision (and the timestamp bookkeeping it depends on) needs to run under
	// _drainGate: that's the only state EvaluateDrain's freeze/commit race cares about. accept() reaches a
	// blocking PTY write, which must never execute while holding a lock shared by every other loaded session.
	private void TryAcceptInput(string slot, bool userInitiated, Action accept) {
		ArgumentNullException.ThrowIfNull(accept);
		bool reevaluate;
		lock (_drainGate) {
			if (_drainInputFrozen) {
				return;
			}

			if (userInitiated) {
				_lastInputTimestamps[slot] = _time.GetTimestamp();
			}
			reevaluate = _drainExit is not null;
		}

		accept();

		if (reevaluate) {
			EvaluateDrain();
		}
	}

	private void CommitDrainRestart(Action exit) {
		_drainTick?.Cancel();
		// Persist the latest shell terminal size so the post-restart pre-spawn is born at the reattaching xterm's width.
		_sessionStore.Flush();
		// Best-effort heads-up; the page also shows the overlay when the socket drops mid-drain, so a
		// push lost to the shutdown race still surfaces.
		_messages.Host.Feature("updates").Publish("restarting", WireJson.Default.EmptyPayload, EmptyPayload.Value);
		Log("[weavie] update drain complete - restarting");
		exit();
	}

	private async Task DrainTickLoopAsync(CancellationToken ct) {
		try {
			while (!ct.IsCancellationRequested) {
				await Task.Delay(DrainTickInterval, ct).ConfigureAwait(false);
				EvaluateDrain();
			}
		} catch (OperationCanceledException) {
			// Commit or dispose ended the drain.
		}
	}

	internal void EvaluateDrainForTest() => EvaluateDrain();
}

internal sealed record DrainPending(IReadOnlyList<DrainHold> Holds, bool Manual);

internal sealed record DrainHold(string Session, string Reason);
