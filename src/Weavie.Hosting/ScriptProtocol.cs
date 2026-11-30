using Weavie.Core.Scripts;
using Weavie.Hosting.Messaging;

namespace Weavie.Hosting;

// The session feature 'scripts': its armed scripts as rows, and one script's full record. Times are Unix milliseconds.
internal static class ScriptProtocol {
	public static ScriptListItem Item(ArmedScript script, long revision) => new(
		script.Id, script.Name, script.Description, script.IntervalSeconds, script.TimeLimitSeconds, State(script.State),
		script.Runs.Count == 0 ? null : script.Runs[^1].Started.ToUnixTimeMilliseconds(), script.NextRun?.ToUnixTimeMilliseconds(),
		script.Failure, revision);

	public static ScriptDetail Detail(ArmedScript script) => new(
		script.Id, script.Name, script.Description, script.Script, script.IntervalSeconds, script.TimeLimitSeconds, State(script.State),
		script.NextRun?.ToUnixTimeMilliseconds(), script.Failure,
		[.. script.Runs.Select(run => new ScriptRunWire(
			run.Started.ToUnixTimeMilliseconds(), run.Ended?.ToUnixTimeMilliseconds(), run.ExitCode,
			run.Outcome is { } outcome ? Camel(outcome.ToString()) : null, run.Output, run.DroppedBytes,
			[.. run.Calls.Select(call => new ScriptCallWire(call.Tool, call.CommandId, call.Ok, call.DurationMs))], run.Wakes))]);

	public static ScriptSummary Summary(ArmedScript script) => new(script.Name, script.IntervalSeconds);

	private static string State(ScriptState state) => Camel(state.ToString());

	private static string Camel(string name) => char.ToLowerInvariant(name[0]) + name[1..];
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
	long Revision);

/// <summary>Asks for one script's full record.</summary>
internal sealed record ScriptIdMessage(string Id);

/// <summary>One script's full record: its text and its kept runs, oldest first.</summary>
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
	IReadOnlyList<ScriptRunWire> Runs);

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

/// <summary>One registry call a run made.</summary>
internal sealed record ScriptCallWire(string Tool, string? CommandId, bool Ok, long DurationMs);

/// <summary>A live script an action that would pause it names.</summary>
internal sealed record ScriptSummary(string Name, long? EverySeconds);

/// <summary>The session whose live scripts refused an unload, and the scripts.</summary>
internal sealed record ScriptRefusalData(SessionAddress Session, IReadOnlyList<ScriptSummary> Scripts);
