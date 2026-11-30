using System.Diagnostics;

namespace Weavie.Core.Processes;

/// <summary>
/// A redirected child whose macOS session is isolated before its lifetime is exposed to callers. A child started with
/// <see cref="StartGroup"/> leads a process group of its own (a Unix session, a Windows job).
/// </summary>
public sealed partial class OwnedProcess : IDisposable {
	private readonly Process? _managed;
	private readonly bool _group;
	private readonly bool _endsWithLeader;
	private readonly WindowsJob? _job;
	private readonly Lock _gate = new();
	private readonly TaskCompletionSource<int> _exit = new(TaskCreationOptions.RunContinuationsAsynchronously);

	private OwnedProcess(Process process) : this(process, null, endsWithLeader: false) {
	}

	private OwnedProcess(Process process, WindowsJob? job, bool endsWithLeader) {
		_managed = process;
		_job = job;
		_group = job is not null;
		_endsWithLeader = endsWithLeader;
		Id = process.Id;
		StandardInput = process.StartInfo.RedirectStandardInput ? process.StandardInput : StreamWriter.Null;
		StandardOutput = process.StandardOutput;
		StandardError = process.StandardError;
		_ = ObserveManagedExitAsync(process);
	}

	/// <summary>Starts a child with redirected output; macOS uses an atomic native spawn into a new session.</summary>
	public static OwnedProcess Start(ProcessStartInfo info) => Start(info, group: false, endsWithLeader: false);

	/// <summary>
	/// Starts a child that leads a process group of its own: <see cref="KillGroup"/> kills every process still in it,
	/// including descendants that outlived their parent, and so does the child's exit when
	/// <paramref name="endsWithLeader"/> is set. A descendant that starts a session of its own leaves the group.
	/// </summary>
	public static OwnedProcess StartGroup(ProcessStartInfo info, bool endsWithLeader) => Start(info, group: true, endsWithLeader);

	private static OwnedProcess Start(ProcessStartInfo info, bool group, bool endsWithLeader) {
		ArgumentNullException.ThrowIfNull(info);
		if (info.UseShellExecute || !info.RedirectStandardOutput || !info.RedirectStandardError) {
			throw new ArgumentException("Owned children require shell execution disabled and stdout/stderr redirected.", nameof(info));
		}
		var child = OperatingSystem.IsWindows() ? StartWindows(info, group, endsWithLeader) : StartUnix(info, group, endsWithLeader);
		Console.WriteLine($"[process] started host={Environment.ProcessId} child={child.Id} executable={info.FileName}");
		return child;
	}

	// The job exists before the child, and the child is assigned to it as soon as it exists; one that can't be is
	// killed. Process.Start can't start a child suspended, so a descendant started in that gap is outside the job.
	private static OwnedProcess StartWindows(ProcessStartInfo info, bool group, bool endsWithLeader) {
		if (!group) return new OwnedProcess(Process.Start(info) ?? throw new IOException($"Could not start '{info.FileName}'."));
		var job = WindowsJob.Create(killOnClose: endsWithLeader);
		Process? process = null;
		try {
			process = Process.Start(info) ?? throw new IOException($"Could not start '{info.FileName}'.");
			job.Assign(process.Handle);
		} catch {
			job.Terminate();
			job.Dispose();
			if (process is not null) {
				process.Kill(entireProcessTree: true);
				process.Dispose();
			}
			throw;
		}
		return new OwnedProcess(process, job, endsWithLeader);
	}

	/// <summary>The owned child's process id.</summary>
	public int Id { get; }
	/// <summary>The child's input stream.</summary>
	public StreamWriter StandardInput { get; }
	/// <summary>The child's output stream.</summary>
	public StreamReader StandardOutput { get; }
	/// <summary>The child's error stream.</summary>
	public StreamReader StandardError { get; }
	/// <summary>Whether the child has been reaped.</summary>
	public bool HasExited => _exit.Task.IsCompleted;
	/// <summary>The reaped exit code; throws while the child is running.</summary>
	public int ExitCode => HasExited ? _exit.Task.GetAwaiter().GetResult() : throw new InvalidOperationException("The child is still running.");

	/// <summary>Waits until the child is reaped.</summary>
	public Task WaitForExitAsync(CancellationToken ct = default) => _exit.Task.WaitAsync(ct);
	/// <summary>Waits synchronously until the child is reaped.</summary>
	public void WaitForExit() => _exit.Task.GetAwaiter().GetResult();
	/// <summary>Delivers the owned child's exit to its supervisor.</summary>
	public async Task ObserveExitAsync(Action<int> exited) => exited(await _exit.Task.ConfigureAwait(false));

	/// <summary>Terminates the owned child and, when requested, its descendants.</summary>
	public void Kill(bool entireProcessTree) {
		lock (_gate) {
			if (HasExited) return;
			Console.WriteLine($"[process] stopping host={Environment.ProcessId} child={Id} tree={entireProcessTree}");
			if (_managed is { } managed) {
				managed.Kill(entireProcessTree);
			} else {
				using var process = Process.GetProcessById(Id);
				process.Kill(entireProcessTree);
			}
			Console.WriteLine($"[process] stop sent host={Environment.ProcessId} child={Id}");
		}
	}

	/// <summary>Kills every process in the group a <see cref="StartGroup"/> child leads, the child first.</summary>
	public void KillGroup() {
		if (!_group) throw new InvalidOperationException("This child leads no process group.");
		lock (_gate) {
			if (HasExited) return;
			try {
				Kill(entireProcessTree: true);
			} finally {
				EndGroupLocked();
			}
		}
	}

	private void EndGroupLocked() {
		if (_job is { } job) job.Terminate();
		else EndUnixGroupLocked();
	}

	/// <summary>Drains the child's two output streams as lines.</summary>
	public Task DrainLinesAsync(Action<string> output, Action<string> error) =>
		Task.WhenAll(DrainAsync(StandardOutput, output), DrainAsync(StandardError, error));

	private static async Task DrainAsync(StreamReader reader, Action<string> receive) {
		while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line) receive(line);
	}

	private async Task ObserveManagedExitAsync(Process process) {
		try {
			await process.WaitForExitAsync().ConfigureAwait(false);
			lock (_gate) {
				if (_job is { } job) {
					if (_endsWithLeader) job.Terminate();
					job.Dispose();
				}
				_exit.TrySetResult(process.ExitCode);
			}
		} catch (Exception ex) {
			_exit.TrySetException(ex);
		}
	}

	/// <summary>Releases the child's local streams and process handle; the supervisor owns stopping it.</summary>
	public void Dispose() {
		try {
			StandardInput.Dispose();
		} catch (IOException ex) {
			Console.WriteLine($"[process] closed stdin host={Environment.ProcessId} child={Id}: {ex.Message}");
		}
		StandardOutput.Dispose();
		StandardError.Dispose();
		if (_managed is { } process) {
			_ = _exit.Task.ContinueWith(_ => process.Dispose(), CancellationToken.None,
				TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
		}
	}
}
