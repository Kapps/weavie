using System.Text.Json;
using Weavie.Hosting.Messaging;
using Weavie.Scripts;

namespace Weavie.Hosting;

// The session feature 'scripts': its armed scripts as rows, and one script's full record. Times are Unix milliseconds.
internal static class ScriptProtocol {
	public static ScriptListItem Item(ArmedScript script, long revision) => new(
		script.Id, script.Name, script.Description, script.IntervalSeconds, script.TimeLimitSeconds, State(script.State),
		script.Runs.Count == 0 ? null : script.Runs[^1].Started.ToUnixTimeMilliseconds(), script.NextRun?.ToUnixTimeMilliseconds(),
		script.Failure, script.Library?.Entry, revision);

	public static ScriptDetail Detail(ArmedScript script, ArmedScripts scripts) => new(
		script.Id, script.Name, script.Description, script.Script, script.IntervalSeconds, script.TimeLimitSeconds, State(script.State),
		script.NextRun?.ToUnixTimeMilliseconds(), script.Failure,
		[.. script.Runs.Select(run => new ScriptRunWire(
			run.Started.ToUnixTimeMilliseconds(), run.Ended?.ToUnixTimeMilliseconds(), run.ExitCode,
			run.Outcome is { } outcome ? JsonNamingPolicy.CamelCase.ConvertName(outcome.ToString()) : null, run.Output, run.DroppedBytes,
			[.. run.Calls.Select(Call)], run.Wakes))],
		scripts.KeptRuns,
		script.Library is { } source ? Library(source, scripts.CopyFolder(script)) : null);

	private static ScriptLibraryWire Library(ScriptLibrarySource source, string copy) => new(
		source.Entry, ScopeName(source.Scope), source.Path,
		[.. source.Parameters.Select(parameter => new ScriptParameterWire(parameter.Key, parameter.Value))],
		[.. source.Files.Select(file => new ScriptFileWire(file, Path.Combine(copy, file)))]);

	private static ScriptCallWire Call(ScriptCall call) => new(call.Tool, call.CommandId, call.Ok, call.DurationMs, call.Usage);

	public static ScriptLibraryListMessage Library(ScriptLibrary library) => new([.. library.List().Select(entry => new ScriptLibraryEntryWire(
		entry.Name, ScopeName(entry.Scope), Path.Combine(entry.Path, ScriptLibrary.HeaderFile), entry.Header?.Description,
		entry.ShadowedBy is { } shadowedBy ? ScopeName(shadowedBy) : null, entry.Error))]);

	private static string ScopeName(ScriptScope scope) => JsonNamingPolicy.CamelCase.ConvertName(scope.ToString());

	public static ScriptSummary Summary(ArmedScript script) => new(script.Name, script.IntervalSeconds);

	private static string State(ScriptState state) => JsonNamingPolicy.CamelCase.ConvertName(state.ToString());

}

/// <summary>Every script of a session, live or ended, in arming order.</summary>
internal sealed record ScriptListMessage(IReadOnlyList<ScriptListItem> Items);

/// <summary>One script's row; <c>Revision</c> changes whenever anything about the script does.</summary>
internal sealed record ScriptListItem(
	string Id,
	string Name,
	string Description,
	long? EverySeconds,
	long TimeLimitSeconds,
	string State,
	long? LastRunAtMs,
	long? NextRunAtMs,
	string? Failure,
	string? Library,
	long Revision);

/// <summary>Asks for one script's full record.</summary>
internal sealed record ScriptIdMessage(string Id);

/// <summary>One script's full record: its text and its kept runs, oldest first, and how many runs are kept.</summary>
internal sealed record ScriptDetail(
	string Id,
	string Name,
	string Description,
	string Script,
	long? EverySeconds,
	long TimeLimitSeconds,
	string State,
	long? NextRunAtMs,
	string? Failure,
	IReadOnlyList<ScriptRunWire> Runs,
	int KeptRuns,
	ScriptLibraryWire? Library);

/// <summary>The library entry a script was armed from: its scope and folder, the values it was given, and its copied files.</summary>
internal sealed record ScriptLibraryWire(
	string Entry, string Scope, string Path, IReadOnlyList<ScriptParameterWire> Parameters, IReadOnlyList<ScriptFileWire> Files);

/// <summary>Every entry of a session's script library, by name and then the winning scope first.</summary>
internal sealed record ScriptLibraryListMessage(IReadOnlyList<ScriptLibraryEntryWire> Items);

/// <summary>One library entry: its header file, and its description, what shadows it, or why it is invalid.</summary>
internal sealed record ScriptLibraryEntryWire(string Name, string Scope, string HeaderPath, string? Description, string? ShadowedBy, string? Error);

/// <summary>One parameter's value.</summary>
internal sealed record ScriptParameterWire(string Name, string Value);

/// <summary>One copied file: its path in the entry, and where the script's copy of it is.</summary>
internal sealed record ScriptFileWire(string Name, string Path);

/// <summary>One kept run; <c>Outcome</c> is null while it runs.</summary>
internal sealed record ScriptRunWire(
	long StartedAtMs,
	long? EndedAtMs,
	int? ExitCode,
	string? Outcome,
	string Output,
	long DroppedBytes,
	IReadOnlyList<ScriptCallWire> Calls,
	IReadOnlyList<string> Wakes);

/// <summary>One registry call a run made; <c>Usage</c> is a connector call's spend.</summary>
internal sealed record ScriptCallWire(string Tool, string? CommandId, bool Ok, long DurationMs, ScriptCallUsage? Usage);

/// <summary>A live script an action that would pause it names.</summary>
internal sealed record ScriptSummary(string Name, long? EverySeconds);

/// <summary>The session whose live scripts refused an unload, and the scripts.</summary>
internal sealed record ScriptRefusalData(SessionAddress Session, IReadOnlyList<ScriptSummary> Scripts);
