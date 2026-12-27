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
		string emit = await FloodAsync();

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
		// The child gets past the flood only once the line before it was read: a canceled Windows run drops what wasn't.
		var run = Run(
			cancellation.Token,
			"echo started",
			await FloodAsync(),
			Pick(posix: "touch ready", windows: "type nul > ready"),
			Pick(posix: "sleep 300", windows: "ping -n 300 127.0.0.1 > nul"));
		await WaitForFileAsync(Path.Combine(_directory, "ready"));

		await cancellation.CancelAsync();
		var thrown = await Assert.ThrowsAsync<ProcessCanceledException>(() => run).WaitAsync(TimeSpan.FromSeconds(60));

		Assert.Contains("started", thrown.StdOut, StringComparison.Ordinal);
	}

	[Fact]
	public async Task CancellationReachesWhatTheChildIsStillStarting() {
		if (OperatingSystem.IsWindows()) return;
		using var cancellation = new CancellationTokenSource();
		var sink = new RecordingSink();
		// Every sleep holds the output open, so one that escapes the kill holds the run.
		var run = ProcessCapture.RunAsync(
			Shell("i=0; while [ $i -lt 500 ]; do sleep 60 & echo started; i=$((i+1)); done; wait"), sink, cancellation.Token);
		await sink.SeenAsync("started", "");

		await cancellation.CancelAsync();

		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run).WaitAsync(TimeSpan.FromSeconds(30));
	}

	[Fact]
	public async Task AChildLeadsASessionOfItsOwn() {
		if (!OperatingSystem.IsLinux()) return;

		// In the host's session, an interactive shell in a background group would stop itself on the host's terminal.
		var result = await Run(CancellationToken.None, "echo $$", "cut -d' ' -f6 /proc/$$/stat");

		int[] ids = Pids(result.StdOut);
		Assert.Equal(ids[0], ids[1]);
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
	public async Task AGroupRun_EndsWhatTheShellLeftRunning_WhenTheShellExits() {
		if (OperatingSystem.IsWindows()) return;

		// The first sleep still holds stdout: only the group's end lets the run see its output end.
		var result = await ProcessCapture.RunAsync(Group("sleep 600 & echo $!", "(sleep 600 & echo $!)"), CancellationToken.None)
			.WaitAsync(TimeSpan.FromSeconds(30));

		Assert.Equal(0, result.ExitCode);
		foreach (int pid in Pids(result.StdOut)) await GoneAsync(pid);
	}

	[Fact]
	public async Task CancellingAGroupRun_KillsTheWholeGroup_EvenAChildThatOutlivedItsParent() {
		if (OperatingSystem.IsWindows()) return;
		using var cancellation = new CancellationTokenSource();
		var sink = new RecordingSink();
		var run = ProcessCapture.RunAsync(Group("(sleep 600 & echo $!)", "sleep 600"), sink, cancellation.Token);
		await sink.SeenAsync("\n", "");

		await cancellation.CancelAsync();

		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run).WaitAsync(TimeSpan.FromSeconds(30));
		await GoneAsync(Pids(sink.Text(ProcessOutputStream.Out)).Single());
	}

	[Fact]
	public async Task AWriterThatLeftTheGroup_HoldsAGroupRunOnlyUntilCancellation() {
		if (OperatingSystem.IsWindows()) return;
		using var cancellation = new CancellationTokenSource();
		var sink = new RecordingSink();
		var run = ProcessCapture.RunAsync(
			Group(
				LeaveSession,
				"while [ ! -f held ]; do sleep 0.01; done",
				"echo done"),
			sink, cancellation.Token);
		await sink.SeenAsync("done", "");
		int holder = Pids(sink.Text(ProcessOutputStream.Out)).Single();

		try {
			await Task.Delay(300);
			Assert.False(run.IsCompleted, "The run ended while a process outside its group still held its output.");

			await cancellation.CancelAsync();

			await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run).WaitAsync(TimeSpan.FromSeconds(30));
		} finally {
			using var child = Process.GetProcessById(holder);
			child.Kill();
		}
	}

	[Fact]
	public async Task AFailingSink_KillsTheGroupAndFailsTheRun() {
		if (OperatingSystem.IsWindows()) return;

		var run = ProcessCapture.RunAsync(Group("echo out", "sleep 600"), new FailingSink(), CancellationToken.None);

		await Assert.ThrowsAsync<InvalidOperationException>(() => run).WaitAsync(TimeSpan.FromSeconds(30));
	}

	[Fact]
	public async Task AnOrdinaryRun_LeavesWhatTheShellStartedRunning_AndReportsItsOutputAndExitCode() {
		if (OperatingSystem.IsWindows()) return;

		var result = await Run(CancellationToken.None, "sleep 30 >/dev/null 2>&1 & echo $!", "echo out", "exit 3").WaitAsync(TimeSpan.FromSeconds(30));

		int pid = Pids(result.StdOut).First();
		try {
			Assert.Equal(3, result.ExitCode);
			Assert.Equal("out", result.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries)[1]);
			await Task.Delay(200);
			Assert.True(Alive(pid), "The background child was killed with its shell.");
		} finally {
			using var child = Process.GetProcessById(pid);
			child.Kill();
		}
	}

	[Fact]
	public async Task CancellingAfterTheShellExited_KillsWhatItLeftRunning() {
		if (OperatingSystem.IsWindows()) return;
		using var cancellation = new CancellationTokenSource();
		var sink = new RecordingSink();
		var run = ProcessCapture.RunAsync(Shell("echo $$", "sleep 600 & echo $!"), sink, cancellation.Token);
		await sink.SeenAsync("\n", "");
		await Wait.UntilAsync(() => Pids(sink.Text(ProcessOutputStream.Out)).Length == 2);
		int[] pids = Pids(sink.Text(ProcessOutputStream.Out));
		await Wait.UntilAsync(() => !Running(pids[0]));
		Assert.False(run.IsCompleted, "The run ended while what the shell left running still held its output.");

		await cancellation.CancelAsync();

		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run).WaitAsync(TimeSpan.FromSeconds(30));
		foreach (int pid in pids) await GoneAsync(pid);
	}

	[Theory]
	[InlineData("exit 0")]
	[InlineData("sleep 600")]
	public async Task AWriterTheKillCantReach_HoldsARunOnlyUntilCancellation_WhichKeepsWhatWasPrinted(string end) {
		if (OperatingSystem.IsWindows()) return;
		using var cancellation = new CancellationTokenSource();
		using var sink = new HeldSink();
		// The subshell exits at once, so its child is neither in the shell's tree nor in its session.
		static string Until(string file) => $"while [ ! -f {file} ]; do sleep 0.01; done";
		var run = ProcessCapture.RunAsync(
			Shell(Until("reading"), $"({LeaveSession})", Until("held"), Until("taken"), "echo last", "touch printed", end),
			sink, cancellation.Token);
		await File.WriteAllTextAsync(Path.Combine(_directory, "reading"), string.Empty);
		await sink.Holding.WaitAsync(TimeSpan.FromSeconds(30));
		await File.WriteAllTextAsync(Path.Combine(_directory, "taken"), string.Empty);
		await WaitForFileAsync(Path.Combine(_directory, "printed"));
		// Long enough for the shell to exit in the one case, and for the kill to finish while the last line is still unread.
		await Task.Delay(100);
		await cancellation.CancelAsync();
		await Task.Delay(200);
		sink.Release();

		try {
			await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run).WaitAsync(TimeSpan.FromSeconds(10));
			Assert.EndsWith("last\n", sink.Text, StringComparison.Ordinal);
		} finally {
			int[] pids = Pids(sink.Text);
			using var child = Process.GetProcessById(pids[0]);
			child.Kill();
		}
	}

	// Starts a sleep in a session of its own that keeps the output open, prints its id, and creates 'held'.
	private const string LeaveSession =
		"perl -MPOSIX -e 'defined(POSIX::setsid()) or die \"setsid: $!\"; open(my $f, \">held\") or die; close $f; exec @ARGV' sleep 600 & echo $!";

	// Whether the process still runs: an ended one that is not reaped yet doesn't.
	private static bool Running(int pid) {
		using var ps = Process.Start(new ProcessStartInfo("ps", ["-o", "stat=", "-p", $"{pid}"]) { RedirectStandardOutput = true })!;
		string state = ps.StandardOutput.ReadToEnd().Trim();
		return state.Length > 0 && state[0] != 'Z';
	}

	private static int[] Pids(string output) =>
		[.. output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(line => line.All(char.IsAsciiDigit)).Select(line => int.Parse(line, CultureInfo.InvariantCulture))];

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

	// The command that prints more than a pipe holds.
	private async Task<string> FloodAsync() {
		await File.WriteAllTextAsync(Path.Combine(_directory, "flood.txt"), new string('w', FloodBytes));
		return Pick(posix: "cat flood.txt", windows: "type flood.txt");
	}

	private Task<ProcessCaptureResult> Run(CancellationToken ct, params string[] commands) => ProcessCapture.RunAsync(Shell(commands), ct);

	private ProcessCaptureRequest Group(params string[] commands) => Shell(commands) with { GroupEndsOnExit = true };

	private ProcessCaptureRequest Shell(params string[] commands) =>
		SetupShell.Request(string.Join(Pick(posix: "; ", windows: " & "), commands), _directory);

	private sealed class FailingSink : IProcessOutputSink {
		public void Write(ProcessOutputStream stream, ReadOnlySpan<byte> chunk) => throw new InvalidOperationException("The sink failed.");
	}

	// Keeps the first chunk's delivery waiting, so what the child prints next is still in the pipe.
	private sealed class HeldSink : IProcessOutputSink, IDisposable {
		private readonly TaskCompletionSource _holding = new(TaskCreationOptions.RunContinuationsAsynchronously);
		private readonly ManualResetEventSlim _released = new();
		private volatile string _text = "";

		public Task Holding => _holding.Task;

		public string Text => _text;

		public void Release() => _released.Set();

		public void Write(ProcessOutputStream stream, ReadOnlySpan<byte> chunk) {
			_text += System.Text.Encoding.UTF8.GetString(chunk);
			_holding.TrySetResult();
			_released.Wait();
		}

		public void Dispose() => _released.Dispose();
	}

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
