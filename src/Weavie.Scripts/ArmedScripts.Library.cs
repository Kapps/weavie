namespace Weavie.Scripts;

/// <summary>An interval given at arm: seconds between run starts, or null to run once.</summary>
/// <param name="Seconds">Seconds between run starts; null runs it once.</param>
public readonly record struct ScriptInterval(long? Seconds);

/// <summary>What the agent asks for when it arms a library entry.</summary>
/// <param name="Name">The row's name; arming a live name replaces it.</param>
/// <param name="Entry">The library entry's name; the winning scope is armed.</param>
/// <param name="Parameters">The values given, by parameter name.</param>
/// <param name="Description">The row's description; null takes the entry's.</param>
/// <param name="Interval">The schedule; null takes the entry's.</param>
/// <param name="TimeLimitSeconds">How long one run may take; null takes the entry's.</param>
public sealed record LibraryScriptArming(
	string Name, string Entry, IReadOnlyDictionary<string, string> Parameters, string? Description, ScriptInterval? Interval, long? TimeLimitSeconds);

/// <summary>The library entry a script was armed from, and the values its parameters took.</summary>
/// <param name="Entry">The entry's name.</param>
/// <param name="Scope">The scope it was armed from.</param>
/// <param name="Path">The entry's folder when it was armed.</param>
/// <param name="Parameters">Every declared parameter's value, defaults included.</param>
/// <param name="Files">The files copied for the script, relative to its copy and '/'-separated.</param>
public sealed record ScriptLibrarySource(
	string Entry, ScriptScope Scope, string Path, IReadOnlyDictionary<string, string> Parameters, IReadOnlyList<string> Files);

// Arming a library entry: the winning entry's header fills the arming, and its folder is copied for the script.
public sealed partial class ArmedScripts {
	/// <summary>The folder holding <paramref name="script"/>'s copy of its library entry.</summary>
	public string CopyFolder(ArmedScript script) {
		ArgumentNullException.ThrowIfNull(script);
		return System.IO.Path.Combine(_environment.CopiesFolder, script.Id);
	}

	/// <summary>
	/// Arms library entry <paramref name="arming"/> names, as <see cref="ArmAsync(ScriptArming, CancellationToken)"/> arms
	/// a script, over a copy of the entry's folder; a refusal leaves no script and no copy.
	/// </summary>
	public async Task<ArmedScript> ArmFromLibraryAsync(LibraryScriptArming arming, CancellationToken ct) {
		ArgumentNullException.ThrowIfNull(arming);
		var entries = _environment.Library.List();
		var entry = entries.FirstOrDefault(entry => entry.Name == arming.Entry && entry.ShadowedBy is null) switch {
			ScriptLibraryEntry.Valid valid => valid,
			ScriptLibraryEntry.Invalid invalid => throw new ScriptException(
				$"Library entry '{invalid.Name}' at {invalid.Path} is invalid: {invalid.Error} Nothing was armed."),
			_ => throw new ScriptException($"The library has no entry '{arming.Entry}'. {Available(entries)} Nothing was armed."),
		};
		var header = entry.Header;
		var source = new ScriptLibrarySource(entry.Name, entry.Scope, entry.Path, Values(entry.Name, header, arming.Parameters), entry.Files);
		var resolved = new ScriptArming(
			arming.Name,
			arming.Description ?? header.Description,
			header.Run,
			arming.Interval is { } interval ? interval.Seconds : header.IntervalSeconds,
			arming.TimeLimitSeconds ?? header.TimeLimitSeconds);
		Validate(resolved);
		string id = NewId();
		string copy = System.IO.Path.Combine(_environment.CopiesFolder, id);
		try {
			Copy(entry, copy);
			return await ArmAsync(resolved, id, source, ct).ConfigureAwait(false);
		} catch {
			_environment.Library.Files.DeleteFolder(copy);
			throw;
		}
	}

	// Deletes each copy no saved script owns, as a crash between a copy and its arm, or a failed delete, leaves.
	private void DeleteOrphanCopies() {
		HashSet<string> owned;
		lock (_gate) owned = [.. _document.Scripts.Select(script => script.Id)];
		IReadOnlyList<ScriptLibraryItem> copies;
		try {
			copies = _environment.Library.Files.List(_environment.CopiesFolder);
		} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
			_host.Notify($"Weavie couldn't read the script copies at {_environment.CopiesFolder}: {ex.Message}");
			return;
		}
		foreach (var item in copies.Where(item => !owned.Contains(item.Name))) {
			DeleteCopy(System.IO.Path.Combine(_environment.CopiesFolder, item.Name));
		}
	}

	private void DeleteCopy(string folder) {
		try {
			_environment.Library.Files.DeleteFolder(folder);
		} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
			_host.Notify($"Weavie couldn't delete the script copy at {folder}: {ex.Message} It tries again when the session next loads.");
		}
	}

	private static string Available(IReadOnlyList<ScriptLibraryEntry> entries) {
		var valid = ScriptLibrary.Armable(entries).Select(entry => entry.Name).ToList();
		return valid.Count == 0 ? "The library has no valid entries." : $"Its entries are: {string.Join(", ", valid)}.";
	}

	// Each declared parameter's value: the given one, else its default; refuses an undeclared or a missing one.
	private static Dictionary<string, string> Values(string entry, ScriptHeader header, IReadOnlyDictionary<string, string> given) {
		var declared = header.Parameters.ToDictionary(parameter => parameter.Name, StringComparer.Ordinal);
		var unknown = given.Keys.Where(name => !declared.ContainsKey(name)).Order(StringComparer.Ordinal).ToList();
		if (unknown.Count > 0) {
			string names = declared.Count == 0 ? "it declares none" : $"it declares {string.Join(", ", declared.Keys)}";
			throw new ScriptException($"Library entry '{entry}' has no parameter {string.Join(", ", unknown.Select(name => $"'{name}'"))}; {names}. Nothing was armed.");
		}
		var missing = header.Parameters.Where(parameter => parameter.Default is null && !given.ContainsKey(parameter.Name)).ToList();
		if (missing.Count > 0) {
			throw new ScriptException(
				$"Library entry '{entry}' needs {string.Join("; ", missing.Select(parameter => $"'{parameter.Name}' ({parameter.Description})"))}. Nothing was armed.");
		}
		return header.Parameters.ToDictionary(
			parameter => parameter.Name, parameter => given.TryGetValue(parameter.Name, out string? value) ? value : parameter.Default!, StringComparer.Ordinal);
	}

	private void Copy(ScriptLibraryEntry.Valid entry, string copy) {
		var files = _environment.Library.Files;
		try {
			foreach (string file in entry.Files) {
				files.CopyFile(System.IO.Path.Combine(entry.Path, file), System.IO.Path.Combine(copy, file));
			}
		} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
			throw new ScriptException($"Library entry '{entry.Name}' could not be copied from {entry.Path} to {copy}: {ex.Message} Nothing was armed.");
		}
	}
}
