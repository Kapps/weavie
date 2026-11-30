using System.Security.Cryptography;
using System.Text;
using Weavie.Core.Configuration;

namespace Weavie.Core.Scripts;

/// <summary>
/// A session's armed scripts: the saved set, one tick loop per live script, and the wakes waiting for the agent. Every
/// change is saved; a script that was running when the worker stopped is re-armed with its run marked interrupted.
/// See docs/specs/token-free-waiting/design.md.
/// </summary>
public sealed class ArmedScripts : IScriptRegistry, IAsyncDisposable {
	/// <summary>The longest script text Weavie arms, in UTF-8 bytes.</summary>
	public const int MaxScriptBytes = 64 * 1024;

	private readonly ScriptEnvironment _environment;
	private readonly IScriptHost _host;
	private readonly Lock _gate = new();
	private readonly Dictionary<string, ScriptRunner> _runners = new(StringComparer.Ordinal);
	private ArmedScriptsDocument _document;
	private bool _disposed;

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

	/// <inheritdoc/>
	public IReadOnlyList<ArmedScript> Snapshot() {
		lock (_gate) return _document.Scripts;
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
	public async Task<ArmedScript> ArmAsync(ScriptArming arming) {
		ArgumentNullException.ThrowIfNull(arming);
		Validate(arming);
		var now = _environment.Time.GetUtcNow();
		var script = new ArmedScript {
			Id = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8)),
			Name = arming.Name.Trim(),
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
		List<ScriptRunner> replaced = [];
		Commit(document => {
			if (_disposed) throw new ScriptException("The session is closing; nothing was armed.");
			foreach (var old in document.Scripts.Where(old => old.Name == script.Name)) {
				if (_runners.Remove(old.Id, out var runner)) replaced.Add(runner);
			}
			StartLocked(script, now);
			return document with { Scripts = [.. document.Scripts.Where(old => old.Name != script.Name), script] };
		});
		foreach (var runner in replaced) await runner.EndAsync(stop: true).ConfigureAwait(false);
		return script;
	}

	/// <summary>Stops script <paramref name="id"/>, killing a live run; false when it is not live.</summary>
	public async Task<bool> StopAsync(string id) => await EndAsync(script => script.Id == id).ConfigureAwait(false) > 0;

	/// <summary>Stops every live script armed in <paramref name="turn"/> or later, as a Rewind before that turn requires.</summary>
	public Task EndArmedFromAsync(long turn) => EndAsync(script => script.ArmedTurn >= turn);

	/// <summary>Ends every script and drops every row and pending wake, telling the user which were live and why.</summary>
	public async Task EndAllAsync(string reason) {
		List<ScriptRunner> ended = [];
		List<string> names = [];
		Commit(document => {
			names.AddRange(document.Scripts.Where(script => script.Live).Select(script => script.Name));
			ended.AddRange(_runners.Values);
			_runners.Clear();
			return ArmedScriptsDocument.Empty;
		});
		foreach (var runner in ended) await runner.EndAsync(stop: true).ConfigureAwait(false);
		if (names.Count > 0) _host.Notify($"Ended scripts {string.Join(", ", names.Select(name => $"'{name}'"))}: {reason}.");
	}

	/// <summary>Removes and returns the saved wakes, for the session to send as one turn.</summary>
	public IReadOnlyList<ScriptWake> TakeWakes() {
		IReadOnlyList<ScriptWake> taken = [];
		Commit(document => {
			taken = document.PendingWakes;
			return document with { PendingWakes = [] };
		});
		return taken;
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
		foreach (var runner in paused) await runner.EndAsync(stop: false).ConfigureAwait(false);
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

	internal void RunEnded(string id, ScriptRun run, ScriptState state, string? failure, DateTimeOffset? next) => Update(id, script => script with {
		State = script.State == ScriptState.Running ? state : script.State,
		Failure = script.State == ScriptState.Running ? failure : script.Failure,
		NextRun = script.State == ScriptState.Running ? next : script.NextRun,
		Runs = [.. script.Runs.Select(kept => kept.Started == run.Started ? run : kept)],
	});

	internal void Wake(ScriptWake wake) {
		Commit(document => document with { PendingWakes = [.. document.PendingWakes, wake] });
		_host.QueueWake(wake);
	}

	private async Task<int> EndAsync(Func<ArmedScript, bool> ends) {
		List<ScriptRunner> ended = [];
		Commit(document => document with {
			Scripts = [.. document.Scripts.Select(script => {
				if (!script.Live || !ends(script)) return script;
				if (_runners.Remove(script.Id, out var runner)) ended.Add(runner);
				return script with { State = ScriptState.Stopped, NextRun = null };
			})],
		});
		foreach (var runner in ended) await runner.EndAsync(stop: true).ConfigureAwait(false);
		return ended.Count;
	}

	private void Update(string id, Func<ArmedScript, ArmedScript> change) =>
		Commit(document => document with { Scripts = [.. document.Scripts.Select(script => script.Id == id ? change(script) : script)] });

	// Applies a change under the gate and saves it; a failed save is shown to the user, never thrown into a run.
	private void Commit(Func<ArmedScriptsDocument, ArmedScriptsDocument> change) {
		string? failure = null;
		lock (_gate) {
			_document = change(_document);
			try {
				_environment.Store.Save(_document);
			} catch (ScriptException ex) {
				failure = ex.Message;
			}
		}
		if (failure is not null) _host.Notify(failure);
		Changed?.Invoke();
	}

	private void StartLocked(ArmedScript script, DateTimeOffset due) {
		var runner = new ScriptRunner(this, _environment, script);
		_runners.Add(script.Id, runner);
		runner.Start(due);
	}

	/// <summary>How many of each script's most recent runs are kept.</summary>
	public int KeptRuns => (int)Math.Max(1, _environment.Settings.RequireInt(ScriptSettings.KeptRuns));

	private static void Validate(ScriptArming arming) {
		if (arming.Name.Trim().Length == 0) throw new ScriptException("armScript needs a 'name'.");
		if (arming.Description.Trim().Length == 0) throw new ScriptException("armScript needs a 'description'.");
		if (arming.Script.Trim().Length == 0) throw new ScriptException("armScript needs a 'script'.");
		int bytes = Encoding.UTF8.GetByteCount(arming.Script);
		if (bytes > MaxScriptBytes) throw new ScriptException($"The script is {bytes:N0} bytes; the limit is {MaxScriptBytes:N0}. Nothing was armed.");
		if (arming.IntervalSeconds is < 1) throw new ScriptException("'interval' must be a whole number of seconds of at least 1, or \"once\".");
		if (arming.TimeLimitSeconds < 1) throw new ScriptException("'timeLimitSeconds' must be a whole number of at least 1.");
	}
}
