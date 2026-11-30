using System.Text.Json;
using Weavie.Core.Connectors;
using Weavie.Core.Scripts;
using Weavie.Hosting.Messaging;

namespace Weavie.Hosting;

// The session feature 'scripts': its armed scripts as rows, and one script's full record. Times are Unix milliseconds.
internal static class ScriptProtocol {
	public static ScriptListItem Item(ArmedScript script, long revision) => new(
		script.Id, script.Name, script.Description, script.IntervalSeconds, script.TimeLimitSeconds, State(script.State),
		script.Runs.Count == 0 ? null : script.Runs[^1].Started.ToUnixTimeMilliseconds(), script.NextRun?.ToUnixTimeMilliseconds(),
		script.Failure, revision);

	public static ScriptDetail Detail(ArmedScript script, int keptRuns) => new(
		script.Id, script.Name, script.Description, script.Script, script.IntervalSeconds, script.TimeLimitSeconds, State(script.State),
		script.NextRun?.ToUnixTimeMilliseconds(), script.Failure,
		[.. script.Runs.Select(run => new ScriptRunWire(
			run.Started.ToUnixTimeMilliseconds(), run.Ended?.ToUnixTimeMilliseconds(), run.ExitCode,
			run.Outcome is { } outcome ? JsonNamingPolicy.CamelCase.ConvertName(outcome.ToString()) : null, run.Output, run.DroppedBytes,
			[.. run.Calls.Select(Call)], run.Wakes))],
		keptRuns);

	private static ScriptCallWire Call(ScriptCall call) => new(call.Tool, call.CommandId, call.Ok, call.DurationMs,
		call.Usage is { Tokens: var tokens } usage
			? new ScriptUsageWire(tokens.InputTokens, tokens.OutputTokens, tokens.CachedInputTokens, tokens.CachedWriteTokens, usage.Cost, usage.Model)
			: null);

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
	int KeptRuns);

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
internal sealed record ScriptCallWire(string Tool, string? CommandId, bool Ok, long DurationMs, ScriptUsageWire? Usage);

/// <summary>What a connector call's turn spent; <c>Cost</c> is null for an agent that reports none.</summary>
internal sealed record ScriptUsageWire(
	long InputTokens, long OutputTokens, long CachedReadTokens, long CachedWriteTokens, ConnectorCost? Cost, string Model);

/// <summary>A live script an action that would pause it names.</summary>
internal sealed record ScriptSummary(string Name, long? EverySeconds);

/// <summary>The session whose live scripts refused an unload, and the scripts.</summary>
internal sealed record ScriptRefusalData(SessionAddress Session, IReadOnlyList<ScriptSummary> Scripts);
