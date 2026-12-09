namespace Weavie.Scripts;

// The saved set's changes: each is applied under the gate and saved, and the wakes it leaves are delivered from it.
public sealed partial class ArmedScripts {
	/// <summary>The saved wakes not yet delivered, oldest first.</summary>
	public IReadOnlyList<ScriptWake> PendingWakes() {
		lock (_gate) return _document.PendingWakes;
	}

	/// <summary>
	/// Hands the saved wakes, oldest first, to <paramref name="send"/> and drops them once it returns; when it throws they
	/// stay saved for the next delivery. Stopping, ending or replacing a script waits for a delivery in progress, so once
	/// that returns none of its wakes is ever sent.
	/// </summary>
	public void Deliver(Action<IReadOnlyList<ScriptWake>> send) {
		ArgumentNullException.ThrowIfNull(send);
		_delivery.Wait();
		try {
			var wakes = PendingWakes();
			if (wakes.Count == 0) return;
			send(wakes);
			Commit(document => document with { PendingWakes = [.. document.PendingWakes.Except(wakes)] });
		} finally {
			_delivery.Release();
		}
	}

	internal bool RunStarted(string id, DateTimeOffset started, DateTimeOffset? next) {
		bool armed = false;
		var run = new ScriptRun { Started = started, Ended = null, ExitCode = null, Outcome = null, Output = "", DroppedBytes = 0, Calls = [], Wakes = [] };
		Update(id, script => {
			if (script.State != ScriptState.Armed) return script;
			if (script.Source is { } source) run = run with { Source = _environment.Sources.Capture(source.Path) };
			armed = true;
			return script with { State = ScriptState.Running, NextRun = next, Runs = [.. script.Runs, run] };
		});
		return armed;
	}

	// The run's record, its script's next state, and a failure's wake land in one saved change.
	internal void RunEnded(ArmedScript ran, ScriptRun run, ScriptState state, ScriptFailure? failure, DateTimeOffset? next) {
		ScriptWake? wake = null;
		Commit(document => {
			var scripts = document.Scripts.Select(script => {
				if (script.Id != ran.Id) return script;
				bool running = script.State == ScriptState.Running;
				if (running && failure is not null) wake = ScriptWake.For(script, failure.Wake);
				return script with {
					State = running ? state : script.State,
					Failure = running ? failure?.Reason : script.Failure,
					NextRun = running ? next : script.NextRun,
					Runs = [.. script.Runs.Select(kept => kept.Started == run.Started ? run with { Source = kept.Source } : kept)],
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

	private void Update(string id, Func<ArmedScript, ArmedScript> change) =>
		Commit(document => document with { Scripts = [.. document.Scripts.Select(script => script.Id == id ? change(script) : script)] });

	private async Task DropWakesAsync(Func<ArmedScriptsDocument, ArmedScriptsDocument> change, CancellationToken ct) {
		if (await TryDropWakesAsync(change, ct).ConfigureAwait(false) is { } failure) _host.Notify(failure);
	}

	private async Task<string?> TryDropWakesAsync(Func<ArmedScriptsDocument, ArmedScriptsDocument> change, CancellationToken ct) {
		await _delivery.WaitAsync(ct).ConfigureAwait(false);
		try {
			return TryCommit(change);
		} finally {
			_delivery.Release();
		}
	}

	// Applies a change under the gate and saves it; a failed save is shown to the user, never thrown into a run.
	private void Commit(Func<ArmedScriptsDocument, ArmedScriptsDocument?> change) {
		if (TryCommit(change) is { } failure) _host.Notify(failure);
	}

	// A null change skips persistence and publication. Dropped copies are deleted only after a successful save.
	private string? TryCommit(Func<ArmedScriptsDocument, ArmedScriptsDocument?> change) {
		string? failure = null;
		List<ArmedScript> dropped = [];
		lock (_gate) {
			var before = _document;
			if (change(before) is not { } changed) return null;
			_document = Prune(changed);
			try {
				_environment.Store.Save(_document);
				var kept = _document.Scripts.Select(script => script.Id).ToHashSet(StringComparer.Ordinal);
				dropped.AddRange(before.Scripts.Where(script => script.Library is not null && !kept.Contains(script.Id)));
				_environment.Sources.Retain(_document.Scripts.SelectMany(SourceVersions).ToHashSet(StringComparer.Ordinal));
			} catch (Exception ex) when (ex is ScriptException or IOException or UnauthorizedAccessException) {
				failure = ex.Message;
			}
		}
		foreach (var script in dropped) DeleteCopy(CopyFolder(script));
		Changed?.Invoke();
		return failure;
	}

	private static IEnumerable<string> SourceVersions(ArmedScript script) =>
		script.Runs.Select(run => run.Source?.Version).Append(script.Source?.Armed.Version).OfType<string>();

	/// <summary>Reads an archived source revision referenced by this session's script.</summary>
	public string ReadSource(string id, string version) {
		lock (_gate) {
			var script = _document.Scripts.FirstOrDefault(row => row.Id == id);
			if (script is null || !SourceVersions(script).Contains(version, StringComparer.Ordinal)) {
				throw new ScriptException("This script source is no longer retained.");
			}
			return _environment.Sources.Read(version);
		}
	}

	/// <summary>Applies the current history limit to all saved scripts and their archived sources.</summary>
	public void ApplyRetention() => Commit(document => _disposed ? null : document);

	private ArmedScriptsDocument Prune(ArmedScriptsDocument document) {
		int limit = KeptRuns;
		var ended = document.Scripts.Where(script => !script.Live).ToList();
		if (ended.Count <= limit && document.Scripts.All(script => script.Runs.Count <= limit)) return document;
		var dropped = ended.SkipLast(limit).Select(script => script.Id).ToHashSet(StringComparer.Ordinal);
		return document with {
			Scripts = [.. document.Scripts.Where(script => !dropped.Contains(script.Id)).Select(script =>
				script.Runs.Count <= limit ? script : script with { Runs = [.. script.Runs.TakeLast(limit)] })],
		};
	}
}
