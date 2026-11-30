using System.Diagnostics;
using System.Globalization;
using Weavie.Core.Processes;
using Xunit;

namespace Weavie.Core.Tests;

/// <summary>
/// The pipe discipline <see cref="ProcessCapture"/> exists to own: both streams drained concurrently well past the
/// OS pipe buffer, a start failure reported rather than thrown, and a canceled run killed with its output kept.
/// Every child runs through the platform shell out of a temp working directory, so no command needs quoting.
/// </summary>
public sealed class ProcessCaptureTests : IDisposable {
	// Comfortably past a pipe buffer on every platform (64 KiB on Linux, 4-8 KiB typical on Windows): a child
	// writing this much blocks forever on the write unless its reader is already draining.
	private const int FloodBytes = 512 * 1024;

	private readonly string _directory = Directory.CreateTempSubdirectory("weavie-capture-").FullName;

	public void Dispose() => Directory.Delete(_directory, recursive: true);

	[Fact]
	public async Task DrainsBothStreamsPastThePipeBuffer() {
		await File.WriteAllTextAsync(Path.Combine(_directory, "flood.txt"), new string('w', FloodBytes));
		string emit = Pick(posix: "cat flood.txt", windows: "type flood.txt");

		// The deadlock this type exists to prevent: a chatty child fills a pipe nobody is reading and blocks on the
		// write forever, so only a bounded wait ever ends the call. Reading one stream at a time deadlocks too.
		var result = await Run(CancellationToken.None, emit, $"{emit} 1>&2").WaitAsync(TimeSpan.FromSeconds(60));

		Assert.Null(result.StartFailure);
		Assert.Equal(0, result.ExitCode);
		Assert.Equal(FloodBytes, result.StdOut.Count(character => character == 'w'));
		Assert.Equal(FloodBytes, result.StdErr.Count(character => character == 'w'));
	}

	[Fact]
	public async Task ReportsAMissingExecutableInsteadOfThrowing() {
		var result = await ProcessCapture.RunAsync(
			new ProcessCaptureRequest { FileName = "weavie-no-such-tool", Arguments = [] }, CancellationToken.None);

		Assert.NotNull(result.StartFailure);
		Assert.Equal(-1, result.ExitCode);
		Assert.Equal(string.Empty, result.StdOut);
		Assert.Equal(string.Empty, result.StdErr);
	}

	[Fact]
	public async Task ReportsTheExitCodeAndKeepsTheStreamsApart() {
		var result = await Run(CancellationToken.None, "echo out", "echo problem 1>&2", "exit 3");

		Assert.Null(result.StartFailure);
		Assert.Equal(3, result.ExitCode);
		Assert.Contains("out", result.StdOut, StringComparison.Ordinal);
		Assert.DoesNotContain("problem", result.StdOut, StringComparison.Ordinal);
		Assert.Contains("problem", result.StdErr, StringComparison.Ordinal);
	}

	[Fact]
	public async Task WritesStandardInputVerbatimAndClosesIt() {
		var result = await ProcessCapture.RunAsync(
			new ProcessCaptureRequest { FileName = "sort", Arguments = [], StandardInput = "beta\nalpha\n" },
			CancellationToken.None);

		Assert.Null(result.StartFailure);
		Assert.Equal(0, result.ExitCode);
		// Exact: an encoding preamble ahead of the child's first line would corrupt it and show up right here.
		Assert.Equal("alpha beta", result.StdOut.ReplaceLineEndings(" ").Trim());
		Assert.DoesNotContain("\uFEFF", result.StdOut, StringComparison.Ordinal);
	}

	[Fact]
	public async Task AppliesTheWorkingDirectoryAndEnvironment() {
		var result = await ProcessCapture.RunAsync(
			new ProcessCaptureRequest {
				FileName = Pick(posix: "/bin/sh", windows: "cmd.exe"),
				Arguments = [
					Pick(posix: "-c", windows: "/c"),
					Pick(posix: "printf %s $WEAVIE_PROBE; pwd", windows: "echo %WEAVIE_PROBE%& cd"),
				],
				WorkingDirectory = _directory,
				Environment = new Dictionary<string, string>(StringComparer.Ordinal) { ["WEAVIE_PROBE"] = "seen" },
			},
			CancellationToken.None);

		Assert.Equal(0, result.ExitCode);
		Assert.Contains("seen", result.StdOut, StringComparison.Ordinal);
		Assert.Contains(Path.GetFileName(_directory), result.StdOut, StringComparison.Ordinal);
	}

	[Fact]
	public async Task CancellationKillsTheTreeAndKeepsWhatTheChildPrinted() {
		using var cancellation = new CancellationTokenSource();
		var run = Run(
			cancellation.Token,
			"echo started",
			Pick(posix: "touch ready", windows: "type nul > ready"),
			Pick(posix: "sleep 300", windows: "ping -n 300 127.0.0.1 > nul"));
		await WaitForFileAsync(Path.Combine(_directory, "ready"));

		await cancellation.CancelAsync();
		var thrown = await Assert.ThrowsAsync<ProcessCanceledException>(() => run).WaitAsync(TimeSpan.FromSeconds(60));

		Assert.Contains("started", thrown.StdOut, StringComparison.Ordinal);
	}

	[Fact]
	public async Task ASinkTakesEachStreamsOutputWhileTheChildStillRuns() {
		var sink = new RecordingSink();
		var run = ProcessCapture.RunAsync(
			Shell("echo out", "echo problem 1>&2", Pick(posix: "while [ ! -f go ]; do sleep 0.05; done; exit 4", windows: "for /l %i in () do @if exist go exit 4")),
			sink, CancellationToken.None);

		await sink.SeenAsync("out", "problem");
		Assert.False(run.IsCompleted);
		await File.WriteAllTextAsync(Path.Combine(_directory, "go"), string.Empty);

		Assert.Equal(new ProcessExit(4, null), await run.WaitAsync(TimeSpan.FromSeconds(60)));
	}

	[Fact]
	public async Task CancellingASinkRunKillsTheTreeAfterDeliveringWhatTheChildPrinted() {
		using var cancellation = new CancellationTokenSource();
		var sink = new RecordingSink();
		var run = ProcessCapture.RunAsync(
			Shell("echo started", Pick(posix: "sleep 300", windows: "ping -n 300 127.0.0.1 > nul")), sink, cancellation.Token);
		await sink.SeenAsync("started", "");

		await cancellation.CancelAsync();

		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run).WaitAsync(TimeSpan.FromSeconds(60));
	}

	[Fact]
	public async Task ARunWhoseGroupEndsOnExit_KillsWhatTheShellLeftInTheBackground() {
		if (OperatingSystem.IsWindows()) return;

		var result = await ProcessCapture.RunAsync(Shell("sleep 600 & echo $!", "(tail -f /dev/null & echo $!)") with { GroupEndsOnExit = true }, CancellationToken.None)
			.WaitAsync(TimeSpan.FromSeconds(30));

		Assert.Equal(0, result.ExitCode);
		foreach (string pid in result.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries)) await GoneAsync(int.Parse(pid, CultureInfo.InvariantCulture));
	}

	[Fact]
	public async Task AnOrdinaryRun_LeavesWhatTheShellStartedInTheBackgroundRunning() {
		if (OperatingSystem.IsWindows()) return;

		var result = await Run(CancellationToken.None, "sleep 30 >/dev/null 2>&1 & echo $!").WaitAsync(TimeSpan.FromSeconds(30));

		int pid = int.Parse(result.StdOut.Trim(), CultureInfo.InvariantCulture);
		try {
			Assert.Equal(0, result.ExitCode);
			await Task.Delay(200);
			Assert.True(Alive(pid), "The background child was killed with its shell.");
		} finally {
			using var child = Process.GetProcessById(pid);
			child.Kill();
		}
	}

	[Fact]
	public async Task ARunWhoseGroupEndsOnExit_HandsOverEverythingTheGroupWrote_WithoutWaitingForAHolderOutsideIt() {
		if (OperatingSystem.IsWindows()) return;

		var result = await ProcessCapture.RunAsync(
			Shell("setsid sh -c 'touch held; exec sleep 600' & echo $!", "while [ ! -f held ]; do sleep 0.01; done", "head -c 300000 /dev/zero | tr '\\0' w") with { GroupEndsOnExit = true }, CancellationToken.None)
			.WaitAsync(TimeSpan.FromSeconds(30));

		string[] lines = result.StdOut.Split('\n', 2);
		try {
			Assert.Equal(300_000, lines[1].Count(character => character == 'w'));
		} finally {
			using var holder = Process.GetProcessById(int.Parse(lines[0], CultureInfo.InvariantCulture));
			holder.Kill();
		}
	}

	[Fact]
	public async Task CancellingHandsOverWhatTheGroupWroteBeforeItWasKilled() {
		if (OperatingSystem.IsWindows()) return;
		using var cancellation = new CancellationTokenSource();
		var sink = new RecordingSink();
		var run = ProcessCapture.RunAsync(
			Shell("head -c 200000 /dev/zero | tr '\\0' w", "touch ready", "sleep 600"), sink, cancellation.Token);
		await WaitForFileAsync(Path.Combine(_directory, "ready"));

		await cancellation.CancelAsync();

		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run).WaitAsync(TimeSpan.FromSeconds(30));
		Assert.Equal(200_000, sink.Text(ProcessOutputStream.Out).Length);
	}

	[Fact]
	public async Task CancellingIsNotHeldByInputADescendantNeverReads() {
		if (OperatingSystem.IsWindows()) return;
		using var cancellation = new CancellationTokenSource();
		// The shell has exited and its output has ended; only the descendant still holds stdin, unread.
		var run = ProcessCapture.RunAsync(
			Shell("exec 3<&0", "sleep 600 <&3 >/dev/null 2>&1 & echo $! > holder", "touch ready") with { StandardInput = new string('i', 1024 * 1024) },
			cancellation.Token);
		await WaitForFileAsync(Path.Combine(_directory, "ready"));
		await Task.Delay(200);
		int holder = int.Parse((await File.ReadAllTextAsync(Path.Combine(_directory, "holder"))).Trim(), CultureInfo.InvariantCulture);

		try {
			await cancellation.CancelAsync();

			await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run).WaitAsync(TimeSpan.FromSeconds(30));
		} finally {
			using var child = Process.GetProcessById(holder);
			child.Kill();
		}
	}

	[Fact]
	public async Task CancellingKillsTheWholeGroup_EvenAChildThatOutlivedItsParent() {
		if (OperatingSystem.IsWindows()) return;
		using var cancellation = new CancellationTokenSource();
		var sink = new RecordingSink();
		var run = ProcessCapture.RunAsync(Shell("(tail -f /dev/null & echo $!)", "sleep 600"), sink, cancellation.Token);
		await sink.SeenAsync("\n", "");

		await cancellation.CancelAsync();

		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run).WaitAsync(TimeSpan.FromSeconds(30));
		await GoneAsync(int.Parse(sink.Text(ProcessOutputStream.Out).Trim(), CultureInfo.InvariantCulture));
	}

	private static async Task GoneAsync(int pid) {
		var deadline = DateTime.UtcNow.AddSeconds(30);
		while (Alive(pid)) {
			Assert.True(DateTime.UtcNow < deadline, $"Process {pid} outlived its run.");
			await Task.Delay(20);
		}
	}

	private static bool Alive(int pid) {
		try {
			using var process = Process.GetProcessById(pid);
			return !process.HasExited;
		} catch (ArgumentException) {
			return false;
		}
	}

	private static async Task WaitForFileAsync(string path) {
		var deadline = DateTime.UtcNow.AddSeconds(60);
		while (!File.Exists(path)) {
			Assert.True(DateTime.UtcNow < deadline, $"The child never created {path}.");
			await Task.Delay(20);
		}
	}

	private Task<ProcessCaptureResult> Run(CancellationToken ct, params string[] commands) => ProcessCapture.RunAsync(Shell(commands), ct);

	private ProcessCaptureRequest Shell(params string[] commands) =>
		SetupShell.Request(string.Join(Pick(posix: "; ", windows: " & "), commands), _directory);

	private sealed class RecordingSink : IProcessOutputSink {
		private readonly Dictionary<ProcessOutputStream, string> _text = new() { [ProcessOutputStream.Out] = "", [ProcessOutputStream.Error] = "" };

		public void Write(ProcessOutputStream stream, ReadOnlySpan<byte> chunk) {
			lock (_text) _text[stream] += System.Text.Encoding.UTF8.GetString(chunk);
		}

		public async Task SeenAsync(string output, string error) {
			var deadline = DateTime.UtcNow.AddSeconds(60);
			while (!Seen(ProcessOutputStream.Out, output) || !Seen(ProcessOutputStream.Error, error)) {
				Assert.True(DateTime.UtcNow < deadline, $"The sink never received '{output}' and '{error}'.");
				await Task.Delay(20);
			}
		}

		public string Text(ProcessOutputStream stream) {
			lock (_text) return _text[stream];
		}

		private bool Seen(ProcessOutputStream stream, string text) {
			lock (_text) return _text[stream].Contains(text, StringComparison.Ordinal);
		}
	}

	private static string Pick(string posix, string windows) => OperatingSystem.IsWindows() ? windows : posix;
}
