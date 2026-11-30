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
	/// Runs <paramref name="request"/> to completion. If <paramref name="ct"/> fires first the child's process group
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
	/// arrives. The child leads a process group of its own: the run ends when the child exits, and everything it left
	/// running then is killed. If <paramref name="ct"/> fires first the whole group is killed, the sink is handed nothing
	/// more, and an <see cref="OperationCanceledException"/> is thrown.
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
			process = OwnedProcess.StartGroup(StartInfo(request));
		} catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException) {
			return new ProcessExit(-1, ex);
		}

		using (process) {
			// A pipe read is not interruptible, so the pumps take no token: killing the group closes the pipes. Draining
			// stdout and stderr together is the point of this type — reading one at a time, or only after the child
			// exits, deadlocks as soon as the other's buffer fills. A process that left the group can hold a pipe open,
			// so the wait for the pumps observes the token and an abandoned pump delivers nothing more.
			var stdin = FeedAsync(process.StandardInput, request.StandardInput);
			var delivery = new Delivery(sink);
			var output = Task.WhenAll(
				PumpAsync(process.StandardOutput.BaseStream, ProcessOutputStream.Out, delivery),
				PumpAsync(process.StandardError.BaseStream, ProcessOutputStream.Error, delivery));
			try {
				await process.WaitForExitAsync(ct).ConfigureAwait(false);
				await output.WaitAsync(ct).ConfigureAwait(false);
			} catch (OperationCanceledException) {
				KillGroup(process);
				await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
				delivery.Seal();
				throw;
			}

			await stdin.ConfigureAwait(false);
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

	// An abandoned pump ends when the last holder of its pipe closes it, or reads from a pipe already disposed.
	private static async Task PumpAsync(Stream pipe, ProcessOutputStream stream, Delivery delivery) {
		byte[] buffer = new byte[81920];
		int read;
		try {
			while ((read = await pipe.ReadAsync(buffer, CancellationToken.None).ConfigureAwait(false)) > 0) {
				delivery.Write(stream, buffer.AsSpan(0, read));
			}
		} catch (Exception ex) when (ex is ObjectDisposedException or IOException) {
		}
	}

	// Serializes the two pumps' chunks into the sink until the run gives up on them.
	private sealed class Delivery(IProcessOutputSink sink) {
		private readonly Lock _gate = new();
		private bool _sealed;

		public void Write(ProcessOutputStream stream, ReadOnlySpan<byte> chunk) {
			lock (_gate) if (!_sealed) sink.Write(stream, chunk);
		}

		public void Seal() {
			lock (_gate) _sealed = true;
		}
	}

	private sealed class BufferingSink : IProcessOutputSink {
		public MemoryStream Out { get; } = new();

		public MemoryStream Error { get; } = new();

		public void Write(ProcessOutputStream stream, ReadOnlySpan<byte> chunk) => (stream == ProcessOutputStream.Error ? Error : Out).Write(chunk);
	}

	// The child can exit between the check and the kill — that race produced the outcome we wanted anyway.
	private static void KillGroup(OwnedProcess process) {
		try {
			process.KillGroup();
		} catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException or ArgumentException) {
		}
	}
}
