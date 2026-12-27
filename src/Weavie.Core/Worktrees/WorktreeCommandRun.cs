using System.Text.RegularExpressions;
using Weavie.Core.Processes;

namespace Weavie.Core.Worktrees;

/// <summary>One run of a worktree's setup or teardown command, which its <see cref="WorktreeCommandRunner"/> owns until it ends.</summary>
public sealed partial class WorktreeCommandRun : IProcessOutputSink {
	private const int LineLimit = 200;

	private readonly Lock _gate = new();
	private readonly MemoryStream _output = new();
	private readonly CancellationTokenSource _stop = new();
	private readonly TimeProvider _time;
	private readonly long _started;

	internal WorktreeCommandRun(WorktreeCommandPhase phase, string worktreePath, TimeProvider time) {
		Phase = phase;
		WorktreePath = worktreePath;
		_time = time;
		_started = time.GetTimestamp();
	}

	/// <summary>Setup or teardown.</summary>
	public WorktreeCommandPhase Phase { get; }

	/// <summary>The worktree the command runs in.</summary>
	public string WorktreePath { get; }

	/// <summary>The shell command, or empty until it is known.</summary>
	public string Command { get; internal set; } = "";

	/// <summary>How long the run has taken so far.</summary>
	public TimeSpan Elapsed => _time.GetElapsedTime(_started);

	/// <summary>Whether the run has outlasted the time after which the user hears about it.</summary>
	public bool IsLong { get; internal set; }

	/// <summary>Everything the command has printed so far, on either stream, in order of arrival.</summary>
	public string Output {
		get {
			lock (_gate) return ProcessOutput.Decode(_output.ToArray());
		}
	}

	/// <summary>The last line of readable text the command has printed, shortened to fit a message; empty when there is none.</summary>
	public string LastLine {
		get {
			string line = ControlSequence().Replace(Output, "")
				.Split(['\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
				.LastOrDefault("");
			return line.Length > LineLimit ? $"{line[..LineLimit]}…" : line;
		}
	}

	// A terminal title or link (OSC), a colour or cursor move (CSI), or a shorter escape.
	[GeneratedRegex(@"\x1b(?:\][^\x07\x1b]*(?:\x07|\x1b\\)?|\[[0-?]*[ -/]*[@-~]|[ -/]*[0-~])")]
	private static partial Regex ControlSequence();

	internal CancellationToken Stopping => _stop.Token;

	internal Task<WorktreeCommandResult> Completion { get; set; } = null!;

	/// <summary>Kills the command and what it started, and waits for it to end; false when it had already ended by itself.</summary>
	public async Task<bool> StopAsync() {
		await _stop.CancelAsync().ConfigureAwait(false);
		await ((Task)Completion).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
		return Completion is { IsCompletedSuccessfully: true, Result.Stopped: true };
	}

	void IProcessOutputSink.Write(ProcessOutputStream stream, ReadOnlySpan<byte> chunk) {
		lock (_gate) _output.Write(chunk);
	}
}
