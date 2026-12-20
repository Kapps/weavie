using System.ComponentModel;
using System.Diagnostics;
using Weavie.Core.Processes;
using Weavie.Hosting.Desktop;

namespace Weavie.Win.Hosting;

/// <summary>
/// Ties every child process this host spawns (Vite, ConPTY shells, language servers, the embedded <c>claude</c>)
/// to the host's lifetime via a Windows Job Object with <c>KILL_ON_JOB_CLOSE</c>: children inherit the job, so
/// the OS reaps them when the host dies by any means. The OS backstop behind <c>ProcessSupervisor</c>'s graceful
/// teardown, which can't run on a hard kill. Best effort — if the job can't be created it logs loudly and runs on.
/// </summary>
internal static class ChildProcessJob {
	// Held for the host's entire lifetime: closing it ourselves trips KILL_ON_JOB_CLOSE (we're a member) and kills
	// the host. The OS closes it on process exit — exactly when surviving children should be reaped.
	private static WindowsJob? _job;

	/// <summary>Creates the kill-on-close job and assigns the current process to it. Idempotent; call once at
	/// startup before any child is spawned, so every child inherits the job.</summary>
	public static void Install() {
		if (_job is not null) {
			return;
		}

		WindowsJob? job = null;
		try {
			job = WindowsJob.Create();
			// Nested jobs (Windows 8+) let this succeed even under a debugger's job: we nest, and our kill-on-close
			// still governs our children.
			job.AssignCurrentProcess();
			_job = job;
		} catch (Win32Exception ex) {
			job?.Dispose();
			Console.Error.WriteLine($"[weavie] orphan guard: {ex.Message} (win32 {ex.NativeErrorCode}); child processes may survive a hard kill of the host");
		}
	}

	internal static Process StartUpdater(ProcessStartInfo start) => DesktopWindowsUpdaterProcess.Start(start,
		_job ?? throw new IOException("The Windows desktop update needs Weavie's child-process job."));
}
