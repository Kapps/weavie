using System.Net;
using Weavie.Core.Agents;
using Weavie.Core.Mcp;
using Weavie.Core.Scripts;
using Xunit;

namespace Weavie.Core.Tests;

public sealed partial class RegistryMcpTests {
	[Fact]
	public async Task AScriptCredential_CallsTools_EachCallIsLogged_AndItIsRefusedOnceRevoked() {
		using var store = NewStore();
		await using var server = TestMcp.Server(Token, FakeDiffPresenter.AlwaysKeep(), [_dir.Path], store);
		server.Start();
		var log = new RecordingCallLog();
		var grant = server.CreateScriptGrant(new ScriptCaller(log, NoStructuredAgentBlocks.Instance));

		using var listed = await CallToolAsync(server, grant.Credential.Token, "listSettings", "{}");
		using var unknown = await CallToolAsync(server, grant.Credential.Token, "runCommand", """{"id":"weavie.nope"}""");
		await grant.DisposeAsync();
		using var revoked = await PostHttpAsync(server.Port, Request(3, "tools/call", """{"name":"listSettings","arguments":{}}"""), grant.Credential.Token);

		Assert.Contains("\"key\"", ToolText(listed), StringComparison.Ordinal);
		Assert.True(unknown.RootElement.GetProperty("result").GetProperty("isError").GetBoolean());
		Assert.Equal([("listSettings", null, true), ("runCommand", "weavie.nope", false)], log.Calls.Select(call => (call.Tool, call.CommandId, call.Ok)));
		Assert.All(log.Calls, call => Assert.True(call.DurationMs >= 0));
		Assert.Equal(HttpStatusCode.Unauthorized, revoked.StatusCode);
	}

	[Fact]
	public async Task OnlyAScriptCredentialCanWakeTheAgent() {
		using var store = NewStore();
		await using var server = TestMcp.Server(Token, FakeDiffPresenter.AlwaysKeep(), [_dir.Path], store);
		server.Start();
		var log = new RecordingCallLog();
		await using var script = server.CreateScriptGrant(new ScriptCaller(log, NoStructuredAgentBlocks.Instance));
		await using var side = server.CreateSideGrant("b7");

		using var fromMain = await CallToolAsync(server, Token, "wake", """{"text":"Checks are green."}""");
		using var fromSide = await CallToolAsync(server, side.Credential.Token, "wake", """{"text":"Checks are green."}""");
		using var fromScript = await CallToolAsync(server, script.Credential.Token, "wake", """{"text":"Checks are green."}""");
		using var empty = await CallToolAsync(server, script.Credential.Token, "wake", """{"text":" "}""");

		Assert.All(new[] { fromMain, fromSide }, refused => Assert.Equal("Only an armed script can wake the agent.", ToolText(refused)));
		Assert.False(fromScript.RootElement.GetProperty("result").TryGetProperty("isError", out _));
		Assert.Equal("wake requires 'text'.", ToolText(empty));
		Assert.Equal(["Checks are green."], log.Wakes);
	}

	private sealed class RecordingCallLog : IRegistryCallLog {
		public List<ScriptCall> Calls { get; } = [];

		public List<string> Wakes { get; } = [];

		public void Record(ScriptCall call) {
			lock (Calls) Calls.Add(call);
		}

		public void Wake(string text) => Wakes.Add(text);
	}
}
