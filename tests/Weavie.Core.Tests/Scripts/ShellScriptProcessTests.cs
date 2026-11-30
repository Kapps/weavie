using Weavie.Core.Scripts;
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
		await _fixture.Scripts.ArmAsync(new ScriptArming("list", "lists scripts", "weavie call listScripts", null, 30));

		await Wait.UntilAsync(() => _fixture.Script("list").State != ScriptState.Running && _fixture.Script("list").Runs.Count > 0, TimeSpan.FromSeconds(30));

		var script = _fixture.Script("list");
		Assert.Equal(ScriptState.Done, script.State);
		Assert.Contains("\"name\":\"list\"", script.Runs[0].Output, StringComparison.Ordinal);
		var call = Assert.Single(script.Runs[0].Calls);
		Assert.Equal(("listScripts", true), (call.Tool, call.Ok));
	}

	[Fact]
	public async Task AScriptThatWakesAndExitsNonZero_FailsWithItsExitCode() {
		if (OperatingSystem.IsWindows()) return;
		await _fixture.Scripts.ArmAsync(new ScriptArming("fail", "fails", """weavie call wake '{"text":"look"}' && echo done && exit 3""", 60, 30));

		await Wait.UntilAsync(() => _fixture.Script("fail").State == ScriptState.Failed, TimeSpan.FromSeconds(30));

		var script = _fixture.Script("fail");
		Assert.StartsWith("exit 3 after ", script.Failure, StringComparison.Ordinal);
		Assert.Equal(["look", "Script 'fail' failed: " + script.Failure + "; it is stopped.\n\nIts output:\nThe agent is woken with this text once it can take a turn.done\n"],
			_fixture.Host.Wakes.Select(wake => wake.Text));
	}
}
