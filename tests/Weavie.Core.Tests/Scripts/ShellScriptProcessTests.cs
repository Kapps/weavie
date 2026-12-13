using Weavie.Core.Scripts;
using Weavie.Scripts;
using Xunit;

namespace Weavie.Core.Tests.Scripts;

/// <summary>Real runs through the setup shell, calling Weavie through the built CLI found in this assembly's <c>script-bin</c>.</summary>
[Collection("Settings")]
public sealed class ShellScriptProcessTests : IAsyncLifetime {
	private readonly ScriptFixture _fixture = new();

	public Task InitializeAsync() =>
		_fixture.OpenAsync(new ShellScriptProcess(_fixture.WorkspaceDirectory, AppContext.BaseDirectory), TimeProvider.System);

	public Task DisposeAsync() => _fixture.DisposeAsync().AsTask();

	[Fact]
	public async Task AScriptCallsWeavieThroughTheCli_AndItsCallsAreLoggedAgainstTheRun() {
		if (OperatingSystem.IsWindows()) return;
		await _fixture.Scripts.ArmAsync(new ScriptArming("list", "lists scripts", "weavie call listScripts", null, 30), CancellationToken.None);

		await Wait.UntilAsync(() => _fixture.Script("list").State != ScriptState.Running && _fixture.Script("list").Runs.Count > 0, TimeSpan.FromSeconds(30));

		var script = _fixture.Script("list");
		Assert.Equal(ScriptState.Done, script.State);
		Assert.Contains("\"name\":\"list\"", script.Runs[0].Output, StringComparison.Ordinal);
		var call = Assert.Single(script.Runs[0].Calls);
		Assert.Equal(("listScripts", true), (call.Tool, call.Ok));
	}

	[Fact]
	public async Task ALibraryRunReadsItsCopyAndParameters_InTheWorktree() {
		string run = OperatingSystem.IsWindows()
			? "type \"%WEAVIE_SCRIPT_DIR%\\note.txt\" & echo %pr%"
			: "cat \"$WEAVIE_SCRIPT_DIR/note.txt\"; echo \"$pr\"";
		string entry = Path.Combine(_fixture.Library.PersonalFolder, "note");
		Directory.CreateDirectory(entry);
		File.WriteAllText(Path.Combine(entry, "SCRIPT.md"),
			$"---\ndescription: Prints its note.\nrun: '{run.Replace("'", "''", StringComparison.Ordinal)}'\ninterval: once\ntimeLimitSeconds: 30\n"
			+ "parameters:\n  pr:\n    description: A PR.\n---\n");
		File.WriteAllText(Path.Combine(entry, "note.txt"), "from the copy\n");

		await _fixture.Scripts.ArmFromLibraryAsync(
			new LibraryScriptArming("note", "note", new Dictionary<string, string> { ["pr"] = "1395" }, null, null, null), CancellationToken.None);
		await Wait.UntilAsync(() => _fixture.Script("note").State != ScriptState.Running && _fixture.Script("note").Runs.Count > 0, TimeSpan.FromSeconds(30));

		var script = _fixture.Script("note");
		Assert.Equal(ScriptState.Done, script.State);
		Assert.Equal(["from the copy", "1395"], script.Runs[0].Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
	}

	[Fact]
	public async Task ARunEndsWhenItsShellExits_AndWhatItLeftInTheBackgroundIsKilled() {
		if (OperatingSystem.IsWindows()) return;
		await _fixture.Scripts.ArmAsync(new ScriptArming("bg", "leaves children", "sleep 600 & (tail -f /dev/null &); echo started", null, 30), CancellationToken.None);

		await Wait.UntilAsync(() => _fixture.Script("bg").State == ScriptState.Done, TimeSpan.FromSeconds(15));

		Assert.Equal("started\n", _fixture.Script("bg").Runs[0].Output);
	}

	[Fact]
	public async Task StoppingARun_EndsItEvenWithAChildThatOutlivedItsParent() {
		if (OperatingSystem.IsWindows()) return;
		var script = await _fixture.Scripts.ArmAsync(
			new ScriptArming("hold", "holds its pipes", "(tail -f /dev/null &); echo started; sleep 600", 60, 600), CancellationToken.None);
		await Wait.UntilAsync(() => _fixture.Script("hold").Runs is [{ Outcome: null }] && _fixture.Script("hold").State == ScriptState.Running, TimeSpan.FromSeconds(15));

		Assert.True(await _fixture.Scripts.StopAsync(script.Id, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(15)));

		Assert.Equal(ScriptRunOutcome.Stopped, _fixture.Script("hold").Runs[0].Outcome);
	}

	[Fact]
	public void OnWindows_TheScriptFileEchoesNothing_ReadsAsUtf8_AndTakesTheWorktreeFromTheEnvironment() =>
		Assert.Equal("@echo off\r\nchcp 65001 >nul\r\ncd /d \"%WEAVIE_SCRIPT_WORKTREE%\" || exit /b 1\r\necho héllo", ShellScriptProcess.CmdFile("echo héllo"));

	[Fact]
	public async Task AScriptThatWakesAndExitsNonZero_FailsWithItsExitCode() {
		if (OperatingSystem.IsWindows()) return;
		await _fixture.Scripts.ArmAsync(new ScriptArming("fail", "fails", """weavie call wake '{"text":"look"}' && echo done && exit 3""", 60, 30), CancellationToken.None);

		await Wait.UntilAsync(() => _fixture.Script("fail").State == ScriptState.Failed, TimeSpan.FromSeconds(30));

		var script = _fixture.Script("fail");
		Assert.StartsWith("exit 3 after ", script.Failure, StringComparison.Ordinal);
		Assert.Equal(["look", "Script 'fail' failed: " + script.Failure + "; it is stopped.\n\nIts output:\nThe agent is woken with this text once it can take a turn.done\n"],
			_fixture.Host.Wakes.Select(wake => wake.Text));
	}
}
