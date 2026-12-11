using System.Globalization;

namespace Weavie.Scripts;

// One armed script's tick loop. Ticks are measured from each run's start; a tick during a live run is skipped, and the
// first skip in a run wakes the agent once. A failure, Weavie's own included, ends the loop and wakes the agent with the
// output tail; the loop itself never faults.
internal sealed class ScriptRunner(ArmedScripts owner, ScriptEnvironment environment, ArmedScript script) {
	/// <summary>The variable a library script's run finds its copy of the entry in.</summary>
	public const string ScriptDirectoryVariable = "WEAVIE_SCRIPT_DIR";

	private readonly CancellationTokenSource _cancel = new();
	private int _ended;
	private volatile bool _stopping;

	/// <summary>The script this runner runs.</summary>
	public ArmedScript Script => script;

	/// <summary>Once the loop, and the loop of the runner it followed, are over; never faults.</summary>
	public Task Completion { get; private set; } = Task.CompletedTask;

	// Waits out <paramref name="predecessor"/>, the last runner of the same name, so two runs of one name never overlap.
	// The first run's timer exists when this returns, so a clock that moves after an arm or resume always meets it.
	public void Start(DateTimeOffset due, Task predecessor) {
		var first = DelayUntilAsync(due, _cancel.Token);
		Completion = Task.Run(async () => {
			await predecessor.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
			await LoopAsync(first, _cancel.Token).ConfigureAwait(false);
		});
	}

	// Kills a live run and ends the loop; later calls only wait. A stop records the run as Stopped; a pause leaves it
	// open, so a reload marks it interrupted.
	public async Task EndAsync(bool stop) {
		if (Interlocked.Exchange(ref _ended, 1) == 0) {
			_stopping = stop;
			await _cancel.CancelAsync().ConfigureAwait(false);
		}
		await Completion.ConfigureAwait(false);
	}

	private async Task LoopAsync(Task first, CancellationToken ct) {
		try {
			ct.ThrowIfCancellationRequested();
			await first.ConfigureAwait(false);
			while (await RunAsync(ct).ConfigureAwait(false) is { } next) await next.ConfigureAwait(false);
		} catch (OperationCanceledException) when (ct.IsCancellationRequested) {
		}
	}

	// One run and the ticks that pass during it; the wait for the next tick, or null when the script is over. That wait's
	// timer exists before the script reads as Armed again, so a clock that moves once it does always meets it.
	private async Task<Task?> RunAsync(CancellationToken ct) {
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
		var wait = tick is { } due ? DelayUntilAsync(due, ct) : null;
		owner.RunEnded(script, run, state, failure, tick);
		return wait;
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
	private async Task<(ScriptRun Run, ScriptState State, ScriptFailure? Failure)> LaunchAsync(DateTimeOffset started, RunLog log, CancellationToken ct) {
		var output = new ScriptOutputTail();
		using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(script.TimeLimitSeconds), environment.Time);
		using var run = CancellationTokenSource.CreateLinkedTokenSource(ct, limit.Token);
		int? exitCode = null;
		ScriptRunOutcome outcome;
		string? failure = null;
		try {
			await using var credential = environment.Credentials.Mint(log);
			var launch = new ScriptLaunch(script.Id, script.Script, environment.WorkingDirectory, LaunchEnvironment(credential.Environment));
			var exit = launch.Environment.TryGetValue(ScriptDirectoryVariable, out string? copy) && !environment.Library.Files.FolderExists(copy)
				? new ScriptExit(-1, new IOException($"its copy of library entry '{script.Library!.Entry}' is missing from {copy}; arm the entry again"))
				: await environment.Process.RunAsync(launch, output, run.Token).ConfigureAwait(false);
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
		// The run's record keeps its output once; only the wake the agent reads carries it too.
		if (failure is not null) log.Note(Failed(failure));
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
		return (ended, state, failure is null ? null : new ScriptFailure(failure, FailureWake(failure, output, text)));
	}

	// The credential's variables, and for a library script its copy's folder and each parameter's value.
	private Dictionary<string, string> LaunchEnvironment(IReadOnlyDictionary<string, string> credential) {
		var variables = new Dictionary<string, string>(credential, StringComparer.Ordinal);
		if (script.Library is { } source) {
			variables[ScriptDirectoryVariable] = owner.CopyFolder(script);
			foreach (var (name, value) in source.Parameters) variables[name] = value;
		}
		return variables;
	}

	private string Failed(string failure) => $"Script '{script.Name}' failed: {failure}; it is stopped.";

	private string FailureWake(string failure, ScriptOutputTail output, string text) {
		string shown = text.Length == 0 ? "It printed nothing."
			: output.DroppedBytes > 0 ? $"Last 64 KB of {Size(output.DroppedBytes + ScriptOutputTail.Capacity)}:\n{text}"
			: $"Its output:\n{text}";
		string from = script.Library is { } source
			? $"\n\nIt runs library entry '{source.Entry}' ({source.Scope.Name()}) from {source.Path}, through its copy at {owner.CopyFolder(script)}."
			: "";
		return $"{Failed(failure)}{from}\n\n{shown}";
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

/// <summary>Why a run failed, and the wake that tells the agent, with the run's output.</summary>
internal sealed record ScriptFailure(string Reason, string Wake);
