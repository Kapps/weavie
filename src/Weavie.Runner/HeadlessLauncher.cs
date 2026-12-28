using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Weavie.Core.Processes;

namespace Weavie.Runner;

/// <summary>
/// Turns a <see cref="WorkspaceBackend"/> into a supervised <c>Weavie.Headless</c> worker process rooted at the
/// workspace root (worktree mode): a plain OS process whose shared HostCore creates per-session worktrees on
/// demand. See docs/specs/remote-sessions.md.
/// </summary>
public sealed class HeadlessLauncher {
	/// <summary>Workers listen on loopback only: the runner is the one door in.</summary>
	internal const string WorkerHost = "127.0.0.1";

	private readonly Func<string> _workerPath;
	private readonly Func<string> _runnerUrl;
	private readonly Action<SupervisorLogEntry>? _log;

	/// <summary>
	/// Creates a launcher that spawns the headless build <paramref name="workerPath"/> resolves — re-read on
	/// every spawn, so an updated <c>current</c> version takes effect on the next launch without touching the
	/// running worker. Each worker reaches this machine's folders and other workspaces at <paramref name="runnerUrl"/>.
	/// </summary>
	public HeadlessLauncher(Func<string> workerPath, Func<string> runnerUrl, Action<SupervisorLogEntry>? log) {
		ArgumentNullException.ThrowIfNull(workerPath);
		ArgumentNullException.ThrowIfNull(runnerUrl);
		_workerPath = workerPath;
		_runnerUrl = runnerUrl;
		_log = log;
	}

	/// <summary>
	/// Builds (does not start) a supervisor that keeps a headless worker for <paramref name="backend"/> alive
	/// under <see cref="RestartPolicy.OnFailure"/>: a crash relaunches with backoff, a clean exit does not.
	/// </summary>
	public ProcessSupervisor BuildSupervisor(WorkspaceBackend backend) {
		ArgumentNullException.ThrowIfNull(backend);

		ProcessSupervisor supervisor = null!;
		OwnedProcess? current = null;

		supervisor = new ProcessSupervisor(
			name: backend.Label,
			start: launch => {
				if (!PortIsFree(backend.Port)) {
					int taken = backend.Port;
					backend.Port = BackendManager.AllocatePort();
					Log(backend, $"port {taken} is held by another listener; moving the worker to {backend.Port}");
				}

				var process = Spawn(backend);
				current = process;
				// Report through this launch's handle so a later restart's exit can't be misattributed.
				_ = process.ObserveExitAsync(launch.NotifyExited);
			},
			stop: () => {
				try {
					if (current is { HasExited: false }) {
						current.Kill(entireProcessTree: true);
					}
				} catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) {
					// Already gone / unkillable; nothing to do.
				}
			},
			options: new SupervisionOptions {
				Policy = RestartPolicy.OnFailure,
				MaxConsecutiveFailures = 3,
				RequireExplicitHealth = true,
			},
			log: _log,
			clock: null);

		return supervisor;
	}

	private void Log(WorkspaceBackend backend, string message) =>
		_log?.Invoke(new SupervisorLogEntry(backend.Label, SupervisorLogLevel.Warning, message));

	/// <summary>
	/// Whether a worker can still bind <paramref name="port"/>. Asking the OS is what makes the repick exact: a
	/// worker that died for its own reasons finds its port free and keeps it.
	/// </summary>
	internal static bool PortIsFree(int port) {
		var listener = new TcpListener(IPAddress.Parse(WorkerHost), port);
		try {
			listener.Start();
			return true;
		} catch (SocketException) {
			return false;
		} finally {
			listener.Stop();
		}
	}

	internal ProcessStartInfo BuildStartInfo(WorkspaceBackend backend) {
		string workerPath = _workerPath();
		backend.Executable = workerPath;
		bool isDll = workerPath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
		var info = new ProcessStartInfo {
			FileName = isDll ? "dotnet" : workerPath,
			WorkingDirectory = backend.WorkspaceRoot ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
			RedirectStandardInput = true,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			UseShellExecute = false,
		};

		if (isDll) {
			info.ArgumentList.Add(workerPath);
		}

		// Workers are network-exposed: --remote requires the token Spawn sends (the worker refuses to start otherwise).
		info.ArgumentList.Add("--remote");
		info.ArgumentList.Add("--port");
		info.ArgumentList.Add(backend.Port.ToString());
		info.ArgumentList.Add("--bind");
		info.ArgumentList.Add(WorkerHost);
		if (backend.WorkspaceRoot is { } folder) {
			info.ArgumentList.Add("--workspace");
			info.ArgumentList.Add(folder);
		}
		info.ArgumentList.Add("--runner");
		info.ArgumentList.Add(_runnerUrl());
		info.ArgumentList.Add("--spawn-contract");
		info.ArgumentList.Add(RunnerIdentity.SpawnContract.ToString());

		return info;
	}

	private OwnedProcess Spawn(WorkspaceBackend backend) {
		var process = OwnedProcess.Start(BuildStartInfo(backend));
		string name = backend.Label;
		void Echo(string? line) {
			if (line is not null) {
				Console.WriteLine($"[{name}] {line}");
			}
		}

		_ = process.DrainLinesAsync(Echo, Echo);
		// Not an argument, which every account on the machine can read, nor a variable, which the worker's children inherit.
		using (process.StandardInput) {
			process.StandardInput.WriteLine(backend.Token);
		}

		return process;
	}
}
