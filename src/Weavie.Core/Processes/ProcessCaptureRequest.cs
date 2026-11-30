using System.Collections.Immutable;

namespace Weavie.Core.Processes;

/// <summary>One child process to run to completion with its output captured.</summary>
public sealed record ProcessCaptureRequest {
	/// <summary>The executable to run, resolved against <c>PATH</c> when it is not a full path.</summary>
	public required string FileName { get; init; }

	/// <summary>Arguments for the executable, each escaped by the runtime — never a command line to re-parse.</summary>
	public required IReadOnlyList<string> Arguments { get; init; }

	/// <summary>Working directory for the child; empty inherits this process's.</summary>
	public string WorkingDirectory { get; init; } = string.Empty;

	/// <summary>Environment variables applied on top of the inherited environment.</summary>
	public IReadOnlyDictionary<string, string> Environment { get; init; } = ImmutableDictionary<string, string>.Empty;

	/// <summary>
	/// Whether the child leads a process group of its own (a Unix process group, a Windows job) that ends with it, as an
	/// armed script does. Its stdin is closed at once. When it exits the group is killed and the run waits for the output
	/// pipes to end; cancellation kills the group and stops waiting, also for a writer that left the group.
	/// </summary>
	public bool GroupEndsOnExit { get; init; }

	/// <summary>Text written to the child's stdin, which is then closed; empty hands it an immediate end of input.</summary>
	public string StandardInput { get; init; } = string.Empty;
}
