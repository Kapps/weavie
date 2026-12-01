using System.Text.Json;
using Weavie.Scripts;
using Xunit;

namespace Weavie.Core.Tests.Scripts;

[Collection("Settings")]
public sealed class ScriptToolsTests : IAsyncLifetime {
	private readonly ScriptFixture _fixture = new();

	public Task InitializeAsync() => _fixture.OpenAsync();

	public Task DisposeAsync() => _fixture.DisposeAsync().AsTask();

	[Fact]
	public async Task ArmScriptArmsIt_AndListScriptsReportsItsStateAndLastRun() {
		using var armed = await _fixture.CallAsync(ScriptFixture.Token, "armScript",
			"""{"name":"pr","description":"Watch the PR","script":"gh pr checks","interval":"once","timeLimitSeconds":"30"}""");
		var run = await _fixture.Process.NextAsync();
		run.Print("all green");
		run.End(0);
		await Wait.UntilAsync(() => _fixture.Script("pr").State == ScriptState.Done);

		using var listed = await _fixture.CallAsync(ScriptFixture.Token, "listScripts", "{}");

		Assert.StartsWith("Armed script 'pr' (id ", ScriptFixture.Text(armed), StringComparison.Ordinal);
		Assert.Equal("gh pr checks", run.Launch.Script);
		using var json = JsonDocument.Parse(ScriptFixture.Text(listed));
		var script = Assert.Single(json.RootElement.GetProperty("scripts").EnumerateArray());
		Assert.Equal(("pr", "done", "once", 30), (script.GetProperty("name").GetString(), script.GetProperty("state").GetString(),
			script.GetProperty("interval").GetString(), script.GetProperty("timeLimitSeconds").GetInt32()));
		var last = script.GetProperty("lastRun");
		Assert.Equal(("succeeded", 0, "all green"), (last.GetProperty("outcome").GetString(), last.GetProperty("exitCode").GetInt32(), last.GetProperty("output").GetString()));
	}

	[Theory]
	[InlineData("""{"name":"a","description":"d","script":"s","timeLimitSeconds":5}""", "armScript requires")]
	[InlineData("""{"name":"a","description":"d","script":"s","interval":0,"timeLimitSeconds":5}""", "'interval' must be")]
	[InlineData("""{"name":"a","description":"","script":"s","interval":5,"timeLimitSeconds":5}""", "needs a 'description'")]
	public async Task ArmScriptRefusesWhatItCannotArm(string arguments, string reason) {
		using var refused = await _fixture.CallAsync(ScriptFixture.Token, "armScript", arguments);

		Assert.True(ScriptFixture.IsError(refused));
		Assert.Contains(reason, ScriptFixture.Text(refused), StringComparison.Ordinal);
		Assert.Empty(_fixture.Scripts.Snapshot());
	}

	[Fact]
	public async Task AScriptReArmingItsOwnName_InstallsItsSuccessor() {
		var first = await _fixture.ArmAsync("self", 60, 30);
		var running = await _fixture.Process.NextAsync();

		using var armed = await _fixture.CallAsync(running.Launch.Environment["WEAVIE_MCP_TOKEN"], "armScript",
			"""{"name":"self","description":"re-armed","script":"echo again","interval":30,"timeLimitSeconds":30}""");

		Assert.False(ScriptFixture.IsError(armed));
		var next = await _fixture.Process.NextAsync();
		Assert.NotEqual(first.Id, next.Launch.ScriptId);
		Assert.Equal(("re-armed", ScriptState.Running), (_fixture.Script("self").Description, _fixture.Script("self").State));
	}
}
