namespace Weavie.Core.Processes;

/// <summary>Which pipe a chunk of a child's output came from.</summary>
public enum ProcessOutputStream {
	/// <summary>The child's stdout.</summary>
	Out,

	/// <summary>The child's stderr.</summary>
	Error,
}

/// <summary>Takes a running child's output as it arrives.</summary>
public interface IProcessOutputSink {
	/// <summary>
	/// One chunk of raw bytes read from <paramref name="stream"/>, valid only for the call. Calls never overlap, and
	/// arrive in the order the two pipes were read. It must not throw: the child would block on a pipe nobody drains.
	/// </summary>
	void Write(ProcessOutputStream stream, ReadOnlySpan<byte> chunk);
}

/// <summary>How one run ended: its exit code, or -1 and why it could not start.</summary>
public readonly record struct ProcessExit(int ExitCode, Exception? StartFailure);
