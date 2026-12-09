using System.Text.Json.Serialization;

namespace Weavie.Scripts;

/// <summary>Where an armed script is in its life.</summary>
public enum ScriptState {
	/// <summary>Waiting for its next run.</summary>
	Armed,

	/// <summary>A run is going.</summary>
	Running,

	/// <summary>A run failed or passed its time limit; it no longer runs.</summary>
	Failed,

	/// <summary>Stopped by the user, <c>/clear</c>, or a Rewind past the turn that armed it.</summary>
	Stopped,

	/// <summary>A <c>once</c> script whose run exited 0.</summary>
	Done,
}

/// <summary>How one run ended.</summary>
public enum ScriptRunOutcome {
	/// <summary>Exited 0.</summary>
	Succeeded,

	/// <summary>Exited non-zero, or could not start.</summary>
	Failed,

	/// <summary>Passed its time limit and was killed.</summary>
	TimedOut,

	/// <summary>Killed because the script was stopped.</summary>
	Stopped,

	/// <summary>Still going when Weavie's worker stopped; not a failure.</summary>
	Interrupted,
}

/// <summary>One registry tool call a run made.</summary>
/// <param name="Tool">The tool name.</param>
/// <param name="CommandId">The command a <c>runCommand</c> call ran; otherwise null.</param>
/// <param name="Ok">Whether the tool succeeded.</param>
/// <param name="DurationMs">How long the call took, in milliseconds.</param>
/// <param name="Usage">What a <c>callConnector</c> call's turn spent; otherwise null.</param>
public sealed record ScriptCall(string Tool, string? CommandId, bool Ok, long DurationMs, ScriptCallUsage? Usage);

/// <summary>What one <c>callConnector</c> call's turn spent.</summary>
/// <param name="InputTokens">Input tokens.</param>
/// <param name="OutputTokens">Output tokens.</param>
/// <param name="CachedReadTokens">Input tokens read from the cache.</param>
/// <param name="CachedWriteTokens">Input tokens written to the cache.</param>
/// <param name="Cost">The turn's cost, or null for an agent that reports none.</param>
/// <param name="Model">The model the turn ran on.</param>
public sealed record ScriptCallUsage(long? InputTokens, long? OutputTokens, long? CachedReadTokens, long? CachedWriteTokens, ScriptCost? Cost, string Model);

/// <summary>A cost an agent reported.</summary>
/// <param name="Amount">The amount.</param>
/// <param name="Currency">Its currency, e.g. <c>USD</c>.</param>
public sealed record ScriptCost(decimal Amount, string Currency);

/// <summary>One agent turn a script asked for, or Weavie asked for on its behalf.</summary>
/// <param name="Id">The wake's own id, by which it leaves the saved queue once delivered.</param>
/// <param name="ScriptId">The id of the script it came from.</param>
/// <param name="ScriptName">The script's name, which heads the turn.</param>
/// <param name="ArmedTurn">The turn that armed the script, so a Rewind past it drops the wake with or without its row.</param>
/// <param name="Text">What the agent is told.</param>
public sealed record ScriptWake(string Id, string ScriptId, string ScriptName, long ArmedTurn, string Text) {
	/// <summary>A new wake from <paramref name="script"/>.</summary>
	public static ScriptWake For(ArmedScript script, string text) {
		ArgumentNullException.ThrowIfNull(script);
		return new(ArmedScripts.NewId(), script.Id, script.Name, script.ArmedTurn, text);
	}
}

/// <summary>One run of an armed script.</summary>
public sealed record ScriptRun {
	/// <summary>The entry file captured at run start, when the launcher names one.</summary>
	public ScriptCapture? Source { get; init; }

	/// <summary>When the run started.</summary>
	public required DateTimeOffset Started { get; init; }

	/// <summary>When it ended; null while it runs, or when it was interrupted by a restart.</summary>
	public required DateTimeOffset? Ended { get; init; }

	/// <summary>Its exit code, when it exited.</summary>
	public required int? ExitCode { get; init; }

	/// <summary>How it ended; null while it runs.</summary>
	public required ScriptRunOutcome? Outcome { get; init; }

	/// <summary>The last <see cref="ScriptOutputTail.Capacity"/> bytes of its merged output.</summary>
	public required string Output { get; init; }

	/// <summary>How many earlier bytes of output were dropped.</summary>
	public required long DroppedBytes { get; init; }

	/// <summary>The registry calls it made.</summary>
	public required IReadOnlyList<ScriptCall> Calls { get; init; }

	/// <summary>The wake texts it, or Weavie for it, queued.</summary>
	public required IReadOnlyList<string> Wakes { get; init; }
}

/// <summary>A script the agent armed: its definition, where it is, and its kept runs.</summary>
public sealed record ArmedScript {
	/// <summary>The id Weavie gave it.</summary>
	public required string Id { get; init; }

	/// <summary>The name shown on its row; unique among live scripts.</summary>
	public required string Name { get; init; }

	/// <summary>What it is for, shown in its tab.</summary>
	public required string Description { get; init; }

	/// <summary>The shell text Weavie runs; Weavie's own copy is the source of truth.</summary>
	public required string Script { get; init; }

	/// <summary>Seconds between run starts; null runs it once.</summary>
	public required long? IntervalSeconds { get; init; }

	/// <summary>How long one run may take.</summary>
	public required long TimeLimitSeconds { get; init; }

	/// <summary>The primary conversation's turn it was armed in.</summary>
	public required long ArmedTurn { get; init; }

	/// <summary>Where it is in its life.</summary>
	public required ScriptState State { get; init; }

	/// <summary>Why it failed, when it did.</summary>
	public required string? Failure { get; init; }

	/// <summary>When it runs next, when it will.</summary>
	public required DateTimeOffset? NextRun { get; init; }

	/// <summary>Its kept runs, oldest first.</summary>
	public required IReadOnlyList<ScriptRun> Runs { get; init; }

	/// <summary>The entry file named by its workspace launcher, when it has one.</summary>
	public ScriptSource? Source { get; init; }

	/// <summary>The library entry it was armed from, when it was.</summary>
	public ScriptLibrarySource? Library { get; init; }

	/// <summary>Whether it still runs.</summary>
	[JsonIgnore]
	public bool Live => State is ScriptState.Armed or ScriptState.Running;
}

/// <summary>What the agent asks for when it arms a script.</summary>
/// <param name="Name">The row's name; arming a live name replaces it.</param>
/// <param name="Description">What it is for.</param>
/// <param name="Script">The shell text.</param>
/// <param name="IntervalSeconds">Seconds between run starts; null runs it once.</param>
/// <param name="TimeLimitSeconds">How long one run may take.</param>
public sealed record ScriptArming(string Name, string Description, string Script, long? IntervalSeconds, long TimeLimitSeconds);

/// <summary>A script request Weavie refuses, or a script state it cannot save; the message is for the agent or user.</summary>
public sealed class ScriptException(string message) : Exception(message);
