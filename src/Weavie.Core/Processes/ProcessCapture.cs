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
	/// arrives. The child leads a process group of its own. The run ends once the child has exited and its output is
	/// read: to its end, or, when <see cref="ProcessCaptureRequest.GroupEndsOnExit"/> kills what the child left running,
	/// up to what the group wrote. If <paramref name="ct"/> fires first the whole group is killed, what it wrote is
	/// handed over, and an <see cref="OperationCanceledException"/> is thrown. A failure to read the output is thrown.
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
			process = OwnedProcess.StartGroup(StartInfo(request), request.GroupEndsOnExit);
		} catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException) {
			return new ProcessExit(-1, ex);
		}

		using (process) {
			// A pipe read is not interruptible, so the pumps take no token. Draining stdout and stderr together is the
			// point of this type — reading one at a time, or only after the child exits, deadlocks as soon as the other's
			// buffer fills. A process outside the group can hold a pipe open, so no wait counts on the pipe's end alone.
			var stdin = FeedAsync(process.StandardInput, request.StandardInput);
			var delivery = new Delivery(sink);
			Pump[] pumps = [
				new(process.StandardOutput.BaseStream, ProcessOutputStream.Out, delivery),
				new(process.StandardError.BaseStream, ProcessOutputStream.Error, delivery),
			];
			try {
				await process.WaitForExitAsync(ct).ConfigureAwait(false);
				await (request.GroupEndsOnExit ? SettleAsync(pumps) : Task.WhenAll(pumps.Select(pump => pump.Completion))).WaitAsync(ct).ConfigureAwait(false);
				await stdin.WaitAsync(ct).ConfigureAwait(false);
			} catch (OperationCanceledException) {
				KillGroup(process);
				await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
				await SettleAsync(pumps).ConfigureAwait(false);
				throw;
			} finally {
				delivery.Seal();
			}
			return new ProcessExit(process.ExitCode, null);
		}
	}

	private static Task SettleAsync(Pump[] pumps) => Task.WhenAll(pumps.Select(pump => pump.SettleAsync()));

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
	// output are the answer, not the failed write. A run that stops waiting abandons the write; it bypasses the
	// writer, so disposing the writer never meets a write in progress.
	private static async Task FeedAsync(StreamWriter stdin, string content) {
		try {
			await stdin.BaseStream.WriteAsync(Utf8.GetBytes(content)).ConfigureAwait(false);
			stdin.Close();
		} catch (Exception ex) when (ex is IOException or ObjectDisposedException) {
		}
	}

	// Reads one output pipe into the delivery. Settling ends it once the pipe holds nothing unread while it waits
	// in a read, so what the group wrote is handed over and a holder outside the group is not waited for.
	private sealed class Pump {
		private readonly Lock _gate = new();
		private readonly Stream _pipe;
		private readonly TaskCompletionSource _settled = new(TaskCreationOptions.RunContinuationsAsynchronously);
		private bool _reading;
		private bool _settling;

		public Pump(Stream pipe, ProcessOutputStream stream, Delivery delivery) {
			_pipe = pipe;
			Completion = RunAsync(stream, delivery);
		}

		// Once the pipe's last writer closed it and every byte was handed over.
		public Task Completion { get; }

		public Task SettleAsync() {
			lock (_gate) {
				_settling = true;
				if (_reading && !PipeProbe.HasUnread(_pipe)) _settled.TrySetResult();
			}
			return _settled.Task;
		}

		private async Task RunAsync(ProcessOutputStream stream, Delivery delivery) {
			byte[] buffer = new byte[81920];
			try {
				while (true) {
					lock (_gate) {
						if (_settling && !PipeProbe.HasUnread(_pipe)) break;
						_reading = true;
					}
					int read = await _pipe.ReadAsync(buffer, CancellationToken.None).ConfigureAwait(false);
					lock (_gate) _reading = false;
					if (read == 0) break;
					delivery.Write(stream, buffer.AsSpan(0, read));
				}
			} catch (Exception ex) when (ex is ObjectDisposedException or IOException && delivery.Sealed) {
				// The run gave up on this pipe and disposed it.
			} catch (Exception ex) {
				_settled.TrySetException(ex);
				throw;
			} finally {
				_settled.TrySetResult();
			}
		}
	}

	// Serializes the two pumps' chunks into the sink until the run is over.
	private sealed class Delivery(IProcessOutputSink sink) {
		private readonly Lock _gate = new();

		public bool Sealed { get; private set; }

		public void Write(ProcessOutputStream stream, ReadOnlySpan<byte> chunk) {
			lock (_gate) if (!Sealed) sink.Write(stream, chunk);
		}

		public void Seal() {
			lock (_gate) Sealed = true;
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
