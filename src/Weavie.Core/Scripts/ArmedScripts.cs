using System.Security.Cryptography;
using System.Text;
using Weavie.Core.Configuration;

namespace Weavie.Core.Scripts;

/// <summary>
/// A session's armed scripts: the saved set, one tick loop per live script, and the wakes waiting for the agent. Every
/// change is saved; a script that was running when the worker stopped is re-armed with its run marked interrupted.
/// Every live script and the <see cref="KeptRuns"/> most recent ended ones are kept. See docs/specs/token-free-waiting/design.md.
/// </summary>
public sealed class ArmedScripts : IScriptRegistry, IAsyncDisposable {
	/// <summary>The longest script text Weavie arms, in UTF-8 bytes.</summary>
	public const int MaxScriptBytes = 64 * 1024;

	/// <summary>The longest interval or time limit Weavie can time, in seconds: a timer's limit, about 49 days.</summary>
	public const long MaxSeconds = (uint.MaxValue - 1L) / 1000;

	private readonly ScriptEnvironment _environment;
	private readonly IScriptHost _host;
	private readonly Lock _gate = new();
	// Arming and ending run one at a time, so a replaced script's run is over before its successor starts.
	private readonly SemaphoreSlim _operations = new(1, 1);
	private readonly Dictionary<string, ScriptRunner> _runners = new(StringComparer.Ordinal);
	private ArmedScriptsDocument _document;
	private bool _disposed;
	private bool _closed;

	/// <summary>Loads the saved scripts; <see cref="Resume"/> starts them.</summary>
	public ArmedScripts(ScriptEnvironment environment, IScriptHost host) {
		ArgumentNullException.ThrowIfNull(environment);
		ArgumentNullException.ThrowIfNull(host);
		_environment = environment;
		_host = host;
		var saved = environment.Store.Document;
		_document = saved with {
			Scripts = [.. saved.Scripts.Select(script => script.State != ScriptState.Running ? script : script with {
				State = ScriptState.Armed,
				NextRun = script.NextRun ?? environment.Time.GetUtcNow(),
				Runs = [.. script.Runs.Select(run => run.Outcome is null ? run with { Outcome = ScriptRunOutcome.Interrupted } : run)],
			})],
		};
	}

	/// <summary>Raised after any script, run or pending wake changes.</summary>
	public event Action? Changed;

	/// <summary>How many of each script's most recent runs, and of the most recent ended scripts, are kept.</summary>
	public int KeptRuns => (int)Math.Max(1, _environment.Settings.RequireInt(ScriptSettings.KeptRuns));

	/// <inheritdoc/>
	public IReadOnlyList<ArmedScript> Snapshot() {
		lock (_gate) return _document.Scripts;
	}

	/// <summary>The saved wakes not yet delivered, oldest first.</summary>
	public IReadOnlyList<ScriptWake> PendingWakes() {
		lock (_gate) return _document.PendingWakes;
	}

	/// <summary>Starts each live script at its saved next run, or at once when that has passed, and re-queues saved wakes.</summary>
	public void Resume() {
		if (_environment.Store.LoadFailure is { } failure) _host.Notify(failure);
		IReadOnlyList<ScriptWake> wakes;
		lock (_gate) {
			ObjectDisposedException.ThrowIf(_disposed, this);
			foreach (var script in _document.Scripts.Where(script => script.Live)) StartLocked(script, script.NextRun ?? _environment.Time.GetUtcNow());
			wakes = _document.PendingWakes;
		}
		Commit(document => document);
		foreach (var wake in wakes) _host.QueueWake(wake);
	}

	/// <inheritdoc/>
	public async Task<ArmedScript> ArmAsync(ScriptArming arming, CancellationToken ct) {
		ArgumentNullException.ThrowIfNull(arming);
		Validate(arming);
		string name = arming.Name.Trim();
		await _operations.WaitAsync(ct).ConfigureAwait(false);
		try {
			lock (_gate) ThrowIfClosedLocked();
			await EndAsync(script => script.Name == name, null, ct).ConfigureAwait(false);
			var now = _environment.Time.GetUtcNow();
			var script = new ArmedScript {
				Id = NewId(),
				Name = name,
				Description = arming.Description,
				Script = arming.Script,
				IntervalSeconds = arming.IntervalSeconds,
				TimeLimitSeconds = arming.TimeLimitSeconds,
				ArmedTurn = _host.CurrentTurnId(),
				State = ScriptState.Armed,
				Failure = null,
				NextRun = now,
				Runs = [],
			};
			Commit(document => {
				ThrowIfClosedLocked();
				StartLocked(script, now);
				return document with { Scripts = [.. document.Scripts.Where(old => old.Name != name), script] };
			});
			return script;
		} finally {
			_operations.Release();
		}
	}

	/// <summary>
	/// Stops script <paramref name="id"/>, killing a live run; false when it is not live. Throws
	/// <see cref="ScriptException"/> when the stop could not be saved.
	/// </summary>
	public async Task<bool> StopAsync(string id, CancellationToken ct) {
		await _operations.WaitAsync(ct).ConfigureAwait(false);
		try {
			var (ended, failure) = await EndAsync(script => script.Id == id, null, ct).ConfigureAwait(false);
			if (failure is not null) {
				throw new ScriptException($"The script is stopped until Weavie restarts, but stopping it could not be saved: {failure}");
			}
			return ended > 0;
		} finally {
			_operations.Release();
		}
	}

	/// <summary>Stops every live script armed in <paramref name="turn"/> or later, as a Rewind before that turn requires, and drops their wakes.</summary>
	public async Task EndArmedFromAsync(long turn, CancellationToken ct) {
		await _operations.WaitAsync(ct).ConfigureAwait(false);
		try {
			if ((await EndAsync(script => script.ArmedTurn >= turn, script => script.ArmedTurn >= turn, ct).ConfigureAwait(false)).Failure is { } failure) {
				_host.Notify(failure);
			}
		} finally {
			_operations.Release();
		}
	}

	/// <summary>Ends every script and drops every row and pending wake, telling the user which were live and why.</summary>
	public async Task EndAllAsync(string reason, CancellationToken ct) {
		await _operations.WaitAsync(ct).ConfigureAwait(false);
		try {
			List<ScriptRunner> ended = [];
			List<string> names = [];
			Commit(document => {
				names.AddRange(document.Scripts.Where(script => script.Live).Select(script => script.Name));
				ended.AddRange(_runners.Values);
				_runners.Clear();
				return ArmedScriptsDocument.Empty;
			});
			await EndRunnersAsync(ended, stop: true).WaitAsync(ct).ConfigureAwait(false);
			if (names.Count > 0) _host.Notify($"Ended scripts {string.Join(", ", names.Select(name => $"'{name}'"))}: {reason}.");
		} finally {
			_operations.Release();
		}
	}

	/// <summary>Drops <paramref name="wakes"/> from the saved queue once the agent has accepted them.</summary>
	public void Delivered(IReadOnlyList<ScriptWake> wakes) {
		ArgumentNullException.ThrowIfNull(wakes);
		var ids = wakes.Select(wake => wake.Id).ToHashSet(StringComparer.Ordinal);
		Commit(document => document with { PendingWakes = [.. document.PendingWakes.Where(wake => !ids.Contains(wake.Id))] });
	}

	/// <summary>
	/// Refuses every later arm, for an unload that pauses the live scripts, and returns true; when some are live and
	/// <paramref name="pause"/> is false, refuses nothing and returns false. <paramref name="live"/> lists them either way.
	/// </summary>
	public bool TryCloseForUnload(bool pause, out IReadOnlyList<ArmedScript> live) {
		lock (_gate) {
			live = [.. _document.Scripts.Where(script => script.Live)];
			if (live.Count > 0 && !pause) return false;
			_closed = true;
			return true;
		}
	}

	/// <summary>Accepts arms again after an unload that did not happen.</summary>
	public void Reopen() {
		lock (_gate) _closed = false;
	}

	/// <summary>Pauses every live script: runs are killed and the saved file keeps them armed.</summary>
	public async ValueTask DisposeAsync() {
		List<ScriptRunner> paused;
		lock (_gate) {
			if (_disposed) return;
			_disposed = true;
			paused = [.. _runners.Values];
			_runners.Clear();
		}
		await EndRunnersAsync(paused, stop: false).ConfigureAwait(false);
	}

	internal bool RunStarted(string id, DateTimeOffset started, DateTimeOffset? next) {
		bool armed = false;
		var run = new ScriptRun { Started = started, Ended = null, ExitCode = null, Outcome = null, Output = "", DroppedBytes = 0, Calls = [], Wakes = [] };
		Update(id, script => {
			if (script.State != ScriptState.Armed) return script;
			armed = true;
			return script with { State = ScriptState.Running, NextRun = next, Runs = [.. script.Runs.TakeLast(KeptRuns - 1), run] };
		});
		return armed;
	}

	// The run's record, its script's next state, and a failure's wake land in one saved change.
	internal void RunEnded(ArmedScript ran, ScriptRun run, ScriptState state, string? failure, DateTimeOffset? next) {
		ScriptWake? wake = null;
		Commit(document => {
			var scripts = document.Scripts.Select(script => {
				if (script.Id != ran.Id) return script;
				bool running = script.State == ScriptState.Running;
				if (running && failure is not null) wake = ScriptWake.For(script, run.Wakes[^1]);
				return script with {
					State = running ? state : script.State,
					Failure = running ? failure : script.Failure,
					NextRun = running ? next : script.NextRun,
					Runs = [.. script.Runs.Select(kept => kept.Started == run.Started ? run : kept)],
				};
			}).ToList();
			return document with { Scripts = scripts, PendingWakes = wake is null ? document.PendingWakes : [.. document.PendingWakes, wake] };
		});
		if (wake is not null) _host.QueueWake(wake);
	}

	// A wake is kept only while its script is live; ending a script drops the wakes it left.
	internal bool Wake(ArmedScript from, string text) {
		ScriptWake? wake = null;
		Commit(document => {
			if (!document.Scripts.Any(script => script.Id == from.Id && script.Live)) return document;
			wake = ScriptWake.For(from, text);
			return document with { PendingWakes = [.. document.PendingWakes, wake] };
		});
		if (wake is null) return false;
		_host.QueueWake(wake);
		return true;
	}

	// Stops the live scripts <paramref name="ends"/> picks and drops the wakes of those it picks and those
	// <paramref name="forgets"/> picks; how many were live, and why saving that failed.
	private async Task<(int Ended, string? Failure)> EndAsync(Func<ArmedScript, bool> ends, Func<ArmedScript, bool>? forgets, CancellationToken ct) {
		List<ScriptRunner> ended = [];
		int live = 0;
		string? failure = TryCommit(document => {
			HashSet<string> dropped = new(StringComparer.Ordinal);
			var scripts = document.Scripts.Select(script => {
				if (forgets?.Invoke(script) == true) dropped.Add(script.Id);
				if (!script.Live || !ends(script)) return script;
				live++;
				dropped.Add(script.Id);
				if (_runners.Remove(script.Id, out var runner)) ended.Add(runner);
				return script with { State = ScriptState.Stopped, NextRun = null };
			}).ToList();
			return document with { Scripts = scripts, PendingWakes = [.. document.PendingWakes.Where(wake => !dropped.Contains(wake.ScriptId))] };
		});
		await EndRunnersAsync(ended, stop: true).WaitAsync(ct).ConfigureAwait(false);
		return (live, failure);
	}

	private static Task EndRunnersAsync(IReadOnlyList<ScriptRunner> runners, bool stop) => Task.WhenAll(runners.Select(runner => runner.EndAsync(stop)));

	private void Update(string id, Func<ArmedScript, ArmedScript> change) =>
		Commit(document => document with { Scripts = [.. document.Scripts.Select(script => script.Id == id ? change(script) : script)] });

	// Applies a change under the gate and saves it; a failed save is shown to the user, never thrown into a run.
	private void Commit(Func<ArmedScriptsDocument, ArmedScriptsDocument> change) {
		if (TryCommit(change) is { } failure) _host.Notify(failure);
	}

	private string? TryCommit(Func<ArmedScriptsDocument, ArmedScriptsDocument> change) {
		string? failure = null;
		lock (_gate) {
			_document = Prune(change(_document));
			try {
				_environment.Store.Save(_document);
			} catch (ScriptException ex) {
				failure = ex.Message;
			}
		}
		Changed?.Invoke();
		return failure;
	}

	private ArmedScriptsDocument Prune(ArmedScriptsDocument document) {
		var ended = document.Scripts.Where(script => !script.Live).ToList();
		if (ended.Count <= KeptRuns) return document;
		var dropped = ended.Take(ended.Count - KeptRuns).ToHashSet();
		return document with { Scripts = [.. document.Scripts.Where(script => !dropped.Contains(script))] };
	}

	private void ThrowIfClosedLocked() {
		if (_disposed) throw new ScriptException("The session is closing; nothing was armed.");
		if (_closed) throw new ScriptException("The session is unloading; nothing was armed.");
	}

	private void StartLocked(ArmedScript script, DateTimeOffset due) {
		var runner = new ScriptRunner(this, _environment, script);
		_runners.Add(script.Id, runner);
		runner.Start(due);
	}

	internal static string NewId() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));

	private static void Validate(ScriptArming arming) {
		if (arming.Name.Trim().Length == 0) throw new ScriptException("armScript needs a 'name'.");
		if (arming.Description.Trim().Length == 0) throw new ScriptException("armScript needs a 'description'.");
		if (arming.Script.Trim().Length == 0) throw new ScriptException("armScript needs a 'script'.");
		int bytes = Encoding.UTF8.GetByteCount(arming.Script);
		if (bytes > MaxScriptBytes) throw new ScriptException($"The script is {bytes:N0} bytes; the limit is {MaxScriptBytes:N0}. Nothing was armed.");
		if (arming.IntervalSeconds is < 1 or > MaxSeconds) {
			throw new ScriptException($"'interval' must be a whole number of seconds from 1 to {MaxSeconds} (about 49 days), or \"once\". Nothing was armed.");
		}
		if (arming.TimeLimitSeconds is < 1 or > MaxSeconds) {
			throw new ScriptException($"'timeLimitSeconds' must be a whole number from 1 to {MaxSeconds} (about 49 days). Nothing was armed.");
		}
	}
}
