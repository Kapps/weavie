using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;

namespace Weavie.Remote.Tests;

/// <summary>
/// Locates the built host dlls and launches them as real processes for black-box auth probing — asserting
/// against exactly what ships (Kestrel pipeline + central auth gate + fail-closed startup).
/// </summary>
internal static class Hosts {
	public static string RepoRoot { get; } = FindRepoRoot();

	// Hosts build in the same configuration as this test assembly; derive it from our own output path.
	public static string Config { get; } =
		AppContext.BaseDirectory.Replace('\\', '/').Contains("/Release/", StringComparison.Ordinal) ? "Release" : "Debug";

	public static string HeadlessDll => Dll("Weavie.Headless");

	public static string RunnerDll => Dll("Weavie.Runner");

	/// <summary>Grabs a free loopback TCP port (bind 0, release, reuse). Racy but fine for tests.</summary>
	public static int FreePort() {
		var listener = new TcpListener(System.Net.IPAddress.Loopback, 0);
		listener.Start();
		try {
			return ((IPEndPoint)listener.LocalEndpoint).Port;
		} finally {
			listener.Stop();
		}
	}

	private static string Dll(string project) =>
		Path.Combine(RepoRoot, "src", project, "bin", Config, "net10.0", $"{project}.dll");

	private static string FindRepoRoot() {
		var dir = new DirectoryInfo(AppContext.BaseDirectory);
		while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "weavie.slnx"))) {
			dir = dir.Parent;
		}

		return dir?.FullName ?? throw new InvalidOperationException("could not locate weavie.slnx above the test output.");
	}
}

/// <summary>
/// A launched host process. <see cref="StartAsync"/> waits for a readiness marker (failing if the process
/// exits first); <see cref="RunToExitAsync"/> runs a process expected to refuse and exit. Disposing asks the
/// host to shut down and waits for it, so it tears down its own children and endpoints.
/// </summary>
public sealed class HostHandle : IAsyncDisposable {
	private readonly Process _process;
	private readonly TempDirectory? _temp;

	private HostHandle(Process process, TempDirectory? temp, int port, string pageUrl, string token) {
		_process = process;
		_temp = temp;
		Port = port;
		PageUrl = pageUrl;
		Token = token;
	}

	public int Port { get; }

	public string BaseUrl => $"http://127.0.0.1:{Port}";

	public string PageUrl { get; }

	public string Token { get; }

	/// <summary>
	/// Starts a host. A runner keeps its state in <paramref name="runnerRoot"/> and gets a temp dir of its own, so the
	/// sockets stranded by the workers it stops with SIGKILL go with the handle.
	/// </summary>
	public static async Task<HostHandle> StartAsync(
		string dll, IReadOnlyList<string> args, int port, string readyMarker, TimeSpan timeout, string? runnerRoot) {
		var output = new StringBuilder();
		var ready = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

		var psi = new ProcessStartInfo("dotnet") {
			RedirectStandardInput = true,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			UseShellExecute = false,
		};
		psi.Environment["WEAVIE_ROOT"] = runnerRoot ?? IsolatedWeavieRoot(args);
		// Short: the worker's hook pipe lives under it, and a Unix socket path is capped near 104 bytes.
		var temp = runnerRoot is not null ? new TempDirectory("h") : null;
		if (temp is not null) {
			psi.Environment[OperatingSystem.IsWindows() ? "TMP" : "TMPDIR"] = temp.Path;
		}
		psi.ArgumentList.Add(dll);
		foreach (string arg in args) {
			psi.ArgumentList.Add(arg);
		}

		var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
		void OnData(object? _, DataReceivedEventArgs e) {
			if (e.Data is null) {
				return;
			}

			lock (output) {
				output.AppendLine(e.Data);
			}

			if (e.Data.Contains(readyMarker, StringComparison.Ordinal)) {
				ready.TrySetResult(e.Data);
			}
		}

		process.OutputDataReceived += OnData;
		process.ErrorDataReceived += OnData;
		process.Exited += (_, _) => ready.TrySetException(
			new InvalidOperationException($"host exited (code {SafeExit(process)}) before ready:\n{Snapshot(output)}"));

		process.Start();
		// A remote worker takes its token here; the other hosts read nothing.
		using (process.StandardInput) {
			process.StandardInput.WriteLine(Tokens.Correct);
		}
		process.BeginOutputReadLine();
		process.BeginErrorReadLine();

		string readyLine;
		try {
			readyLine = await ready.Task.WaitAsync(timeout).ConfigureAwait(false);
			// The banner prints before the port actually binds, so the marker races the listener. Poll a real
			// TCP connect until it accepts to close the race deterministically.
			await WaitForPortAsync(port, process, TimeSpan.FromSeconds(20)).ConfigureAwait(false);
		} catch {
			TreeKill(process);
			await process.WaitForExitAsync().ConfigureAwait(false);
			temp?.Dispose();
			throw new InvalidOperationException($"host did not become ready in {timeout.TotalSeconds:F0}s:\n{Snapshot(output)}");
		}

		string pageUrl = readyLine.Contains("[weavie-headless] open  ", StringComparison.Ordinal)
			? readyLine.Split("open  ", StringSplitOptions.None)[1].Split("  in a browser", StringSplitOptions.None)[0]
			: $"http://127.0.0.1:{port}/";
		string token = Snapshot(output).Split('\n', StringSplitOptions.RemoveEmptyEntries)
			.FirstOrDefault(line => line.StartsWith("[weavie-headless] token ", StringComparison.Ordinal))
			?.Split("token ", StringSplitOptions.None)[1]
			?? string.Empty;
		return new HostHandle(process, temp, port, pageUrl, token);
	}

	private static async Task WaitForPortAsync(int port, Process process, TimeSpan timeout) {
		var deadline = DateTime.UtcNow + timeout;
		while (DateTime.UtcNow < deadline) {
			if (process.HasExited) {
				throw new InvalidOperationException($"host exited (code {SafeExit(process)}) before its port opened.");
			}

			try {
				using var client = new TcpClient();
				await client.ConnectAsync(IPAddress.Loopback, port).WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
				return;
			} catch (Exception ex) when (ex is SocketException or TimeoutException) {
				await Task.Delay(100).ConfigureAwait(false);
			}
		}

		throw new TimeoutException($"port {port} did not start accepting connections in {timeout.TotalSeconds:F0}s.");
	}

	/// <summary>Runs a host expected to refuse + exit; returns its exit code and combined output.</summary>
	public static async Task<(int ExitCode, string Output)> RunToExitAsync(
		string dll, IReadOnlyList<string> args, TimeSpan timeout) {
		var output = new StringBuilder();
		var psi = new ProcessStartInfo("dotnet") {
			RedirectStandardInput = true,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			UseShellExecute = false,
		};
		psi.Environment["WEAVIE_ROOT"] = IsolatedWeavieRoot(args);
		psi.ArgumentList.Add(dll);
		foreach (string arg in args) {
			psi.ArgumentList.Add(arg);
		}

		using var process = new Process { StartInfo = psi };
		process.OutputDataReceived += (_, e) => { if (e.Data is not null) { lock (output) { output.AppendLine(e.Data); } } };
		process.ErrorDataReceived += (_, e) => { if (e.Data is not null) { lock (output) { output.AppendLine(e.Data); } } };
		process.Start();
		process.StandardInput.Close();
		process.BeginOutputReadLine();
		process.BeginErrorReadLine();

		try {
			await process.WaitForExitAsync(new CancellationTokenSource(timeout).Token).ConfigureAwait(false);
		} catch (OperationCanceledException) {
			TreeKill(process);
			throw new InvalidOperationException($"host did not exit in {timeout.TotalSeconds:F0}s (expected refusal):\n{Snapshot(output)}");
		}

		return (process.ExitCode, Snapshot(output));
	}

	private static string IsolatedWeavieRoot(IReadOnlyList<string> args) {
		int workspace = -1;
		for (int index = 0; index < args.Count; index++) {
			if (args[index] == "--workspace") {
				workspace = index;
				break;
			}
		}
		if (workspace < 0 || workspace + 1 >= args.Count) {
			return Path.Combine(Path.GetTempPath(), "weavie-remote-tests", Guid.NewGuid().ToString("N"));
		}
		return Path.Combine(Path.GetFullPath(args[workspace + 1]), ".weavie-test-state");
	}

	/// <summary>Waits for this successfully-started host to exit and returns its exit code.</summary>
	public async Task<int> WaitForExitAsync(TimeSpan timeout) {
		try {
			await _process.WaitForExitAsync().WaitAsync(timeout).ConfigureAwait(false);
		} catch (TimeoutException) {
			throw new InvalidOperationException($"host did not exit in {timeout.TotalSeconds:F0}s after shutdown was requested.");
		}

		return _process.ExitCode;
	}

	/// <summary>Stops the host the way an operator does (SIGTERM, so it releases its pipes), failing if it lingers.</summary>
	public async ValueTask DisposeAsync() {
		try {
			if (OperatingSystem.IsWindows() || _process.HasExited) {
				TreeKill(_process);
			} else if (kill(_process.Id, SIGTERM) != 0) {
				throw new InvalidOperationException($"could not signal host {_process.Id} (errno {Marshal.GetLastPInvokeError()}).");
			}
			await WaitForExitAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(false);
		} catch {
			TreeKill(_process);
			throw;
		} finally {
			_process.Dispose();
			_temp?.Dispose();
		}
	}

	private const int SIGTERM = 15;

	[DllImport("libc", SetLastError = true)]
	private static extern int kill(int pid, int signal);

	private static string Snapshot(StringBuilder output) {
		lock (output) {
			return output.ToString();
		}
	}

	private static int SafeExit(Process process) {
		try {
			return process.ExitCode;
		} catch (InvalidOperationException) {
			return -1;
		}
	}

	private static void TreeKill(Process process) {
		try {
			if (!process.HasExited) {
				process.Kill(entireProcessTree: true);
			}
		} catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) {
		}
	}
}
