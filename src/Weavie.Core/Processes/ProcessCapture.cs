using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace Weavie.Core.Processes;

/// <summary>
/// Runs a child process to completion and captures its output. <see cref="ProcessSupervisor"/> owns long-lived
/// children; this owns the other case — one short run whose exit code and output are the whole answer.
/// <para>
/// It owns the pipe discipline no call site should have to repeat: stdin, stdout and stderr are all serviced
/// concurrently for the child's whole life, so a child that fills an OS pipe buffer can never block on a write
/// nobody is reading. It reports rather than judges: a start failure and a non-zero exit both come back in
/// <see cref="ProcessCaptureResult"/> for the caller to translate.
/// </para>
/// </summary>
public static class ProcessCapture {
	// Encoding.UTF8 carries a BOM preamble, which Process flushes into the child's stdin the moment it starts —
	// corrupting the first line the child reads, and breaking the pipe outright when it has already exited.
	private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

	/// <summary>
	/// Traces each run as an activity named after its executable and tagged with its working directory and
	/// arguments, so operation budgets can count the processes an operation starts.
	/// </summary>
	public static ActivitySource Activities { get; } = new("Weavie.Processes");

	/// <summary>
	/// Runs <paramref name="request"/> to completion. If <paramref name="ct"/> fires first the child's process tree
	/// is killed and a <see cref="ProcessCanceledException"/> carries out what it had printed.
	/// </summary>
	public static async Task<ProcessCaptureResult> RunAsync(ProcessCaptureRequest request, CancellationToken ct) {
		var output = new BufferingSink();
		try {
			var exit = await RunAsync(request, output, ct).ConfigureAwait(false);
			return new ProcessCaptureResult(exit.ExitCode, output.Out.ToArray(), ProcessOutput.Decode(output.Error.ToArray()), exit.StartFailure);
		} catch (OperationCanceledException) {
			throw new ProcessCanceledException(ProcessOutput.Decode(output.Out.ToArray()), ProcessOutput.Decode(output.Error.ToArray()), ct);
		}
	}

	/// <summary>
	/// Runs <paramref name="request"/> to completion, handing <paramref name="sink"/> each chunk of output as it
	/// arrives. If <paramref name="ct"/> fires first the child's process tree is killed and, once the sink holds all
	/// the child printed, an <see cref="OperationCanceledException"/> is thrown.
	/// </summary>
	public static async Task<ProcessExit> RunAsync(ProcessCaptureRequest request, IProcessOutputSink sink, CancellationToken ct) {
		ArgumentNullException.ThrowIfNull(request);
		ArgumentNullException.ThrowIfNull(sink);
		// Tags go in at creation so a listener sees them when the run starts, not only when it stops.
		using var activity = Activities.HasListeners()
			? Activities.StartActivity(request.FileName, ActivityKind.Internal, default(ActivityContext), [
				new("process.working_directory", request.WorkingDirectory),
				new("process.arguments", string.Join(' ', request.Arguments)),
			])
			: null;
		OwnedProcess process;
		try {
			process = OwnedProcess.Start(StartInfo(request));
		} catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException) {
			return new ProcessExit(-1, ex);
		}

		using (process) {
			// None of the three pipes takes the caller's token: a pipe read is not interruptible, so killing the child
			// is what closes them and ends the reads. Draining stdout and stderr together is the point of this type —
			// reading one at a time, or only after the child exits, deadlocks as soon as the other's buffer fills.
			var stdin = FeedAsync(process.StandardInput, request.StandardInput);
			var delivery = new Lock();
			var output = Task.WhenAll(
				PumpAsync(process.StandardOutput.BaseStream, ProcessOutputStream.Out, sink, delivery),
				PumpAsync(process.StandardError.BaseStream, ProcessOutputStream.Error, sink, delivery));
			try {
				await process.WaitForExitAsync(ct).ConfigureAwait(false);
			} catch (OperationCanceledException) {
				KillTree(process);
				await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
				await stdin.ConfigureAwait(false);
				await output.ConfigureAwait(false);
				throw;
			}

			await stdin.ConfigureAwait(false);
			await output.ConfigureAwait(false);
			return new ProcessExit(process.ExitCode, null);
		}
	}

	/// <summary>Blocking <see cref="RunAsync(ProcessCaptureRequest, CancellationToken)"/>, for the synchronous call sites that own a child end to end.</summary>
	public static ProcessCaptureResult Run(ProcessCaptureRequest request, CancellationToken ct) =>
		RunAsync(request, ct).GetAwaiter().GetResult();

	private static ProcessStartInfo StartInfo(ProcessCaptureRequest request) {
		var info = new ProcessStartInfo {
			FileName = request.FileName,
			WorkingDirectory = request.WorkingDirectory,
			RedirectStandardInput = true,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			UseShellExecute = false,
			CreateNoWindow = true,
			// Every tool Weavie captures reads UTF-8; the Windows console codepage would mangle it.
			StandardInputEncoding = Utf8,
		};
		foreach (string argument in request.Arguments) {
			info.ArgumentList.Add(argument);
		}

		foreach (var (name, value) in request.Environment) {
			info.Environment[name] = value;
		}

		return info;
	}

	// A child that exits before its input lands leaves a broken pipe, and it is already gone: its exit code and
	// output are the answer, not the failed write.
	private static async Task FeedAsync(StreamWriter stdin, string content) {
		try {
			await stdin.WriteAsync(content).ConfigureAwait(false);
			stdin.Close();
		} catch (IOException) {
		}
	}

	private static async Task PumpAsync(Stream pipe, ProcessOutputStream stream, IProcessOutputSink sink, Lock delivery) {
		byte[] buffer = new byte[81920];
		int read;
		while ((read = await pipe.ReadAsync(buffer, CancellationToken.None).ConfigureAwait(false)) > 0) {
			lock (delivery) sink.Write(stream, buffer.AsSpan(0, read));
		}
	}

	private sealed class BufferingSink : IProcessOutputSink {
		public MemoryStream Out { get; } = new();

		public MemoryStream Error { get; } = new();

		public void Write(ProcessOutputStream stream, ReadOnlySpan<byte> chunk) => (stream == ProcessOutputStream.Error ? Error : Out).Write(chunk);
	}

	// The child can exit between the check and the kill — that race produced the outcome we wanted anyway.
	private static void KillTree(OwnedProcess process) {
		try {
			if (!process.HasExited) {
				process.Kill(entireProcessTree: true);
			}
		} catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException) {
		}
	}
}
