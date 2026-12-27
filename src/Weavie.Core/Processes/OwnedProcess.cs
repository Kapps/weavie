using System.ComponentModel;
using System.Diagnostics;
using Weavie.Core.Terminal;

namespace Weavie.Core.Processes;

/// <summary>
/// A redirected child whose macOS session is isolated before its lifetime is exposed to callers. A child started with
/// <see cref="StartGroup"/> leads a process group of its own (a Unix session, a Windows job) that ends with it.
/// </summary>
public sealed partial class OwnedProcess : IDisposable {
	// How a child relates to a process group of its own.
	private enum Lead { None, Outlives, EndsWithIt }

	private readonly Process? _managed;
	private readonly bool _group;
	private readonly WindowsJob? _job;
	private readonly Lock _gate = new();
	private readonly TaskCompletionSource<int> _exit = new(TaskCreationOptions.RunContinuationsAsynchronously);
	private readonly TaskCompletionSource _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
	private readonly TaskCompletionSource _released = new();

	private OwnedProcess(Process process) : this(process, job: null) {
	}

	private OwnedProcess(Process process, WindowsJob? job) {
		_managed = process;
		_job = job;
		_group = job is not null;
		Id = process.Id;
		StandardInput = process.StartInfo.RedirectStandardInput ? process.StandardInput : StreamWriter.Null;
		StandardOutput = process.StandardOutput;
		StandardError = process.StandardError;
		_ = ObserveManagedExitAsync(process);
	}

	/// <summary>Starts a child with redirected output; macOS uses an atomic native spawn into a new session.</summary>
	public static OwnedProcess Start(ProcessStartInfo info) => Start(info, Lead.None);

	/// <summary>
	/// Starts a child whose tree kill also reaches what the tree is starting at that moment: on Unix it leads a session
	/// of its own, which outlives it. Once <see cref="Ended"/>, it stays unreaped until <see cref="Release"/>, so a kill
	/// still reaches what it left in that session.
	/// </summary>
	public static OwnedProcess StartLeader(ProcessStartInfo info) => Start(info, Lead.Outlives);

	/// <summary>
	/// Starts a child that leads a process group of its own. Its exit kills every process still in the group, and so
	/// does <see cref="KillGroup"/>; a descendant that starts a Unix session of its own leaves the group.
	/// </summary>
	public static OwnedProcess StartGroup(ProcessStartInfo info) => Start(info, Lead.EndsWithIt);

	private static OwnedProcess Start(ProcessStartInfo info, Lead lead) {
		ArgumentNullException.ThrowIfNull(info);
		if (info.UseShellExecute || !info.RedirectStandardOutput || !info.RedirectStandardError) {
			throw new ArgumentException("Owned children require shell execution disabled and stdout/stderr redirected.", nameof(info));
		}
		var child = OperatingSystem.IsWindows()
			? lead == Lead.EndsWithIt ? StartWindowsGroup(info) : new OwnedProcess(Process.Start(info) ?? throw new IOException($"Could not start '{info.FileName}'."))
			: StartUnix(info, lead);
		Console.WriteLine($"[process] started host={Environment.ProcessId} child={child.Id} executable={info.FileName}");
		return child;
	}

	// Process.Start can't start a child suspended, so a descendant it starts in the microseconds before assignment is
	// outside the job.
	private static OwnedProcess StartWindowsGroup(ProcessStartInfo info) {
		var job = WindowsJob.Create();
		Process process;
		try {
			process = Process.Start(info) ?? throw new IOException($"Could not start '{info.FileName}'.");
		} catch {
			job.Dispose();
			throw;
		}
		try {
			job.Assign(process.Handle);
		} catch (Win32Exception) {
			// A child that already exited has nothing left to end, and its exit code is the run's answer.
			if (!process.HasExited) {
				process.Kill(entireProcessTree: true);
				process.Dispose();
				job.Dispose();
				throw;
			}
		}
		return new OwnedProcess(process, job);
	}

	/// <summary>The owned child's process id.</summary>
	public int Id { get; }
	/// <summary>The child's input stream.</summary>
	public StreamWriter StandardInput { get; }
	/// <summary>The child's output stream.</summary>
	public StreamReader StandardOutput { get; }
	/// <summary>The child's error stream.</summary>
	public StreamReader StandardError { get; }
	/// <summary>Completes when the child ends, which for a <see cref="StartLeader"/> child is before it is reaped.</summary>
	public Task Ended => _ended.Task;
	/// <summary>Lets a <see cref="StartLeader"/> child be reaped once it ends; nothing left in its session can be killed after that.</summary>
	public void Release() => _released.TrySetResult();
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
			if (OperatingSystem.IsWindows()) _managed!.Kill(entireProcessTree);
			else if (entireProcessTree) KillTreeUnix();
			else NativeMethods.kill(Id, NativeMethods.SIGKILL);
			Console.WriteLine($"[process] stop sent host={Environment.ProcessId} child={Id}");
		}
	}

	/// <summary>Kills every process in the group a <see cref="StartGroup"/> child leads; once it has exited, its exit already did.</summary>
	public void KillGroup() {
		if (!_group) throw new InvalidOperationException("This child leads no process group.");
		lock (_gate) {
			if (!HasExited) EndGroupLocked();
		}
	}

	// The leader is unreaped while this runs, so its id still names only its own group.
	private void EndGroupLocked() {
		if (_job is { } job) job.Terminate();
		else NativeMethods.kill(-Id, NativeMethods.SIGKILL);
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
				// The job kills on close: what the child left running ends with it.
				_job?.Dispose();
				_exit.TrySetResult(process.ExitCode);
			}
		} catch (Exception ex) {
			_exit.TrySetException(ex);
		}
		_ended.TrySetResult();
	}

	/// <summary>Releases the child's local streams and process handle; the supervisor owns stopping it.</summary>
	public void Dispose() {
		Release();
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
