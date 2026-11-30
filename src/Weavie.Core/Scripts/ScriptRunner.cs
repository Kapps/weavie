using System.Globalization;
using Weavie.Core.Mcp;

namespace Weavie.Core.Scripts;

// One armed script's tick loop. Ticks are measured from each run's start; a tick during a live run is skipped, and the
// first skip in a run wakes the agent once. A failure, Weavie's own included, ends the loop and wakes the agent with the
// output tail; the loop itself never faults.
internal sealed class ScriptRunner(ArmedScripts owner, ScriptEnvironment environment, ArmedScript script) {
	private readonly CancellationTokenSource _cancel = new();
	private Task _loop = Task.CompletedTask;
	private volatile bool _stopping;

	public void Start(DateTimeOffset due) => _loop = Task.Run(() => LoopAsync(due, _cancel.Token));

	// Kills a live run and ends the loop. A stop records the run as Stopped; a pause leaves it open, so a reload marks it interrupted.
	public async Task EndAsync(bool stop) {
		_stopping = stop;
		await _cancel.CancelAsync().ConfigureAwait(false);
		await _loop.ConfigureAwait(false);
		_cancel.Dispose();
	}

	private async Task LoopAsync(DateTimeOffset due, CancellationToken ct) {
		try {
			await DelayUntilAsync(due, ct).ConfigureAwait(false);
			while (await RunAsync(ct).ConfigureAwait(false) is { } next) await DelayUntilAsync(next, ct).ConfigureAwait(false);
		} catch (OperationCanceledException) when (ct.IsCancellationRequested) {
		}
	}

	// One run and the ticks that pass during it; the next tick, or null when the script is over.
	private async Task<DateTimeOffset?> RunAsync(CancellationToken ct) {
		var started = environment.Time.GetUtcNow();
		var log = new RunLog(owner, script);
		DateTimeOffset? next = script.IntervalSeconds is { } seconds ? started.AddSeconds(seconds) : null;
		if (!owner.RunStarted(script.Id, started, next)) return null;
		using var during = CancellationTokenSource.CreateLinkedTokenSource(ct);
		// The first tick's timer exists before the child starts, so a run that outlives it always meets it.
		var ticks = next is { } first ? SkipTicksAsync(first, log, during.Token) : Task.FromResult<DateTimeOffset?>(null);
		var (run, state, failure) = await LaunchAsync(started, log, ct).ConfigureAwait(false);
		await during.CancelAsync().ConfigureAwait(false);
		var tick = state == ScriptState.Armed ? await ticks.ConfigureAwait(false) : null;
		owner.RunEnded(script, run, state, failure, tick);
		return tick;
	}

	private async Task<DateTimeOffset?> SkipTicksAsync(DateTimeOffset tick, RunLog log, CancellationToken ct) {
		var interval = TimeSpan.FromSeconds(script.IntervalSeconds!.Value);
		var delay = DelayUntilAsync(tick, ct);
		bool woken = false;
		try {
			while (true) {
				await delay.ConfigureAwait(false);
				tick += interval;
				delay = DelayUntilAsync(tick, ct);
				if (woken) continue;
				woken = true;
				_ = log.Wake($"Script '{script.Name}' was still running at its next tick, so that tick was skipped. It runs again at the first tick after this run ends.");
			}
		} catch (OperationCanceledException) when (ct.IsCancellationRequested) {
			return tick;
		}
	}

	// Runs the child with a fresh credential: the run's record, where the script goes next, and why it failed.
	private async Task<(ScriptRun Run, ScriptState State, string? Failure)> LaunchAsync(DateTimeOffset started, RunLog log, CancellationToken ct) {
		var output = new ScriptOutputTail();
		using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(script.TimeLimitSeconds), environment.Time);
		using var run = CancellationTokenSource.CreateLinkedTokenSource(ct, limit.Token);
		int? exitCode = null;
		ScriptRunOutcome outcome;
		string? failure = null;
		try {
			await using var grant = environment.Registry.CreateScriptGrant(new ScriptCaller(log, environment.Blocks));
			var launch = new ScriptLaunch(script.Id, script.Script, environment.WorkingDirectory, environment.Registry.StreamableHttpUrl, grant.Credential.Token);
			var exit = await environment.Process.RunAsync(launch, output, run.Token).ConfigureAwait(false);
			if (exit.StartFailure is { } startFailure) {
				(outcome, failure) = (ScriptRunOutcome.Failed, $"could not start: {startFailure.Message}");
			} else {
				exitCode = exit.ExitCode;
				outcome = exit.ExitCode == 0 ? ScriptRunOutcome.Succeeded : ScriptRunOutcome.Failed;
				if (exit.ExitCode != 0) failure = $"exit {exit.ExitCode} after {Seconds(environment.Time.GetUtcNow() - started)} s";
			}
		} catch (OperationCanceledException) when (!ct.IsCancellationRequested) {
			(outcome, failure) = (ScriptRunOutcome.TimedOut, $"passed its {script.TimeLimitSeconds} s limit");
		} catch (Exception) when (ct.IsCancellationRequested) {
			// A pause leaves the run open, so a reload marks it interrupted.
			if (!_stopping) throw new OperationCanceledException(ct);
			outcome = ScriptRunOutcome.Stopped;
		} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
			(outcome, failure) = (ScriptRunOutcome.Failed, $"could not start: {ex.Message}");
		} catch (Exception ex) {
			(outcome, failure) = (ScriptRunOutcome.Failed, $"Weavie could not run it: {ex.Message}");
		}

		string text = output.Text();
		if (failure is not null) log.Note(FailureWake(failure, output, text));
		var (calls, wakes) = log.Taken();
		var ended = new ScriptRun {
			Started = started,
			Ended = environment.Time.GetUtcNow(),
			ExitCode = exitCode,
			Outcome = outcome,
			Output = text,
			DroppedBytes = output.DroppedBytes,
			Calls = calls,
			Wakes = wakes,
		};
		var state = failure is not null ? ScriptState.Failed
			: outcome == ScriptRunOutcome.Succeeded && script.IntervalSeconds is not null ? ScriptState.Armed
			: ScriptState.Done;
		return (ended, state, failure);
	}

	private string FailureWake(string failure, ScriptOutputTail output, string text) {
		string shown = text.Length == 0 ? "It printed nothing."
			: output.DroppedBytes > 0 ? $"Last 64 KB of {Size(output.DroppedBytes + ScriptOutputTail.Capacity)}:\n{text}"
			: $"Its output:\n{text}";
		return $"Script '{script.Name}' failed: {failure}; it is stopped.\n\n{shown}";
	}

	private Task DelayUntilAsync(DateTimeOffset due, CancellationToken ct) {
		var wait = due - environment.Time.GetUtcNow();
		return Task.Delay(wait > TimeSpan.Zero ? wait : TimeSpan.Zero, environment.Time, ct);
	}

	private static long Seconds(TimeSpan elapsed) => (long)Math.Round(elapsed.TotalSeconds);

	private static string Size(long bytes) => bytes >= 1024 * 1024
		? string.Create(CultureInfo.InvariantCulture, $"{bytes / (1024.0 * 1024):0.#} MB")
		: string.Create(CultureInfo.InvariantCulture, $"{bytes / 1024.0:0.#} KB");

	// One run's registry calls and wakes, folded into its record when it ends.
	private sealed class RunLog(ArmedScripts owner, ArmedScript script) : IRegistryCallLog {
		private readonly Lock _gate = new();
		private readonly List<ScriptCall> _calls = [];
		private readonly List<string> _wakes = [];

		public void Record(ScriptCall call) {
			lock (_gate) _calls.Add(call);
		}

		public bool Wake(string text) {
			if (!owner.Wake(script, text)) return false;
			Note(text);
			return true;
		}

		public void Note(string text) {
			lock (_gate) _wakes.Add(text);
		}

		public (IReadOnlyList<ScriptCall> Calls, IReadOnlyList<string> Wakes) Taken() {
			lock (_gate) return ([.. _calls], [.. _wakes]);
		}
	}
}
