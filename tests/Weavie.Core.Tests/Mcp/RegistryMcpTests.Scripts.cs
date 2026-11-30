using System.Net;
using System.Net.WebSockets;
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
		log.Live = false;
		using var late = await CallToolAsync(server, script.Credential.Token, "wake", """{"text":"Too late."}""");
		Assert.Equal("This script is no longer live, so the agent was not woken.", ToolText(late));
	}

	[Fact]
	public async Task RevokingAScriptCredential_WaitsForTheCallsItAdmitted() {
		using var store = NewStore();
		await using var server = TestMcp.Server(Token, FakeDiffPresenter.AlwaysKeep(), [_dir.Path], store);
		server.Start();
		using var hold = new ManualResetEventSlim(false);
		var log = new RecordingCallLog { Hold = hold };
		var grant = server.CreateScriptGrant(new ScriptCaller(log, NoStructuredAgentBlocks.Instance));
		var call = CallToolAsync(server, grant.Credential.Token, "wake", """{"text":"held"}""");
		await Wait.UntilAsync(() => log.Wakes.Count == 1);

		var revoking = grant.DisposeAsync().AsTask();
		await Task.Delay(100);

		Assert.False(revoking.IsCompleted);
		hold.Set();
		await revoking.WaitAsync(TimeSpan.FromSeconds(5));
		Assert.Equal("wake", Assert.Single(log.Calls).Tool);
		// Revoking cancels the call, so it gets no answer.
		await Record.ExceptionAsync(() => call);
	}

	[Fact]
	public async Task AScriptCredential_CannotHoldAWebSocket() {
		using var store = NewStore();
		await using var server = TestMcp.Server(Token, FakeDiffPresenter.AlwaysKeep(), [_dir.Path], store);
		server.Start();
		await using var grant = server.CreateScriptGrant(new ScriptCaller(new RecordingCallLog(), NoStructuredAgentBlocks.Instance));

		var refused = await Assert.ThrowsAsync<WebSocketException>(() => ConnectBearerAsync(server.Port, grant.Credential.Token));

		Assert.Contains("403", refused.Message, StringComparison.Ordinal);
	}

	[Fact]
	public void ADirectBlockCall_IsRefusedOnceTheRunIsOver() {
		var channel = new DirectAgentBlocks(NoStructuredAgentBlocks.Instance, () => false);
		var operation = new AgentBlockOperation.Update(new AgentBlockRequest { Id = "p95" });

		var refused = Assert.Throws<AgentBlockException>(() => channel.Submit(operation, "told"));

		Assert.Equal("The script's run is over; nothing changed", refused.Message);
	}

	private sealed class RecordingCallLog : IRegistryCallLog {
		public List<ScriptCall> Calls { get; } = [];

		public ManualResetEventSlim? Hold { get; init; }

		public List<string> Wakes { get; } = [];

		public void Record(ScriptCall call) {
			lock (Calls) Calls.Add(call);
		}

		public bool Live { get; set; } = true;

		public bool Wake(string text) {
			if (Live) lock (Wakes) Wakes.Add(text);
			Hold?.Wait();
			return Live;
		}
	}
}
