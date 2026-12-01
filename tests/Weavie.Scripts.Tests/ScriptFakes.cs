using System.Collections.Concurrent;
using System.Text;
using System.Threading.Channels;

namespace Weavie.Scripts.Tests;

/// <summary>Runs that end when a test says so, or are killed when cancelled.</summary>
internal sealed class FakeScriptProcess : IScriptProcess {
	private readonly Channel<FakeScriptRun> _runs = Channel.CreateUnbounded<FakeScriptRun>();

	// While set, a cancelled run only records the kill; the test ends it, as a child slow to die.
	public bool HoldKills { get; set; }

	// Thrown by the next run in place of starting it, as a fault of Weavie's own.
	public Exception? Fault { get; set; }

	public async Task<ScriptExit> RunAsync(ScriptLaunch launch, ScriptOutputTail output, CancellationToken ct) {
		if (Fault is { } fault) {
			Fault = null;
			throw fault;
		}
		var run = new FakeScriptRun(launch, output);
		using var killed = ct.Register(() => {
			run.Killed.TrySetResult();
			if (!HoldKills) run.Exit.TrySetCanceled(ct);
		});
		_runs.Writer.TryWrite(run);
		return await run.Exit.Task;
	}

	public Task<FakeScriptRun> NextAsync() => _runs.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));

	public bool Idle => _runs.Reader.Count == 0;
}

internal sealed class FakeScriptRun(ScriptLaunch launch, ScriptOutputTail output) {
	public ScriptLaunch Launch => launch;

	public TaskCompletionSource<ScriptExit> Exit { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

	public TaskCompletionSource Killed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

	public void Print(string text) => output.Write(Encoding.UTF8.GetBytes(text));

	public void End(int code) => Exit.SetResult(new ScriptExit(code, null));
}

internal sealed class FakeScriptHost : IScriptHost {
	public long Turn { get; set; } = 1;

	public ConcurrentQueue<ScriptWake> Wakes { get; } = new();

	public ConcurrentQueue<string> Notices { get; } = new();

	// While set, a turn read signals TurnRead and waits for this, so a test can cut history between an arm's read and commit.
	public SemaphoreSlim? HeldTurnRead { get; set; }

	public SemaphoreSlim TurnRead { get; } = new(0);

	public long CurrentTurnId() {
		TurnRead.Release();
		HeldTurnRead?.Wait(TimeSpan.FromSeconds(10));
		return Turn;
	}

	public void QueueWake(ScriptWake wake) => Wakes.Enqueue(wake);

	public void Notify(string text) => Notices.Enqueue(text);
}
