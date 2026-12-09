using System.Text.Json;
using Weavie.Core.Agents;
using Weavie.Core.Connectors;
using Weavie.Core.Inference;
using Weavie.Core.Mcp;
using Weavie.Scripts;
using Xunit;

namespace Weavie.Core.Tests;

public sealed partial class RegistryMcpTests {
	private static readonly ConnectorUsage SpentUsage = new(
		new InferenceUsage { TotalTokens = 27607, InputTokens = 2, OutputTokens = 73, CachedInputTokens = 27532, CachedWriteTokens = 0 },
		new ConnectorCost(0.00031m, "USD"), "haiku");

	private static readonly ScriptCallUsage LoggedUsage = new(2, 73, 27532, 0, new ScriptCost(0.00031m, "USD"), "haiku");

	[Fact]
	public async Task CallConnector_ReturnsTheToolsResultAsJson_AndLogsItsUsageOnTheScriptsCall() {
		using var store = NewStore();
		var connectors = new ScriptedConnectors(new ConnectorCallSuccess {
			Result = "the text",
			OtherContent = 1,
			Usage = SpentUsage,
			Cold = false,
			Provider = "claude-acp",
			Elapsed = TimeSpan.FromMilliseconds(1503),
		});
		await using var server = TestMcp.Server(Token, FakeDiffPresenter.AlwaysKeep(), [_dir.Path], store, connectors: connectors);
		server.Start();
		var log = new RecordingCallLog();
		await using var grant = server.CreateScriptGrant(new ScriptCaller(log, NoStructuredAgentBlocks.Instance));

		using var result = await CallToolAsync(server, grant.Credential.Token, "callConnector",
			"""{"tool":"mcp__x__guide","arguments":{"items":["a"]},"timeLimitSeconds":30}""");

		using var json = JsonDocument.Parse(ToolText(result));
		Assert.Equal(
			"""{"result":"the text","otherContent":1,"usage":{"inputTokens":2,"outputTokens":73,"cachedReadTokens":27532,"cachedWriteTokens":0,"totalTokens":27607},"cost":{"amount":0.00031,"currency":"USD"},"provider":"claude-acp","model":"haiku","cold":false,"ms":1503}""",
			json.RootElement.GetRawText());
		var request = Assert.Single(connectors.Requests);
		Assert.Equal(("mcp__x__guide", """{"items":["a"]}""", TimeSpan.FromSeconds(30)), (request.Tool, request.Arguments.GetRawText(), request.TimeLimit));
		var call = Assert.Single(log.Calls);
		Assert.Equal(("callConnector", true, LoggedUsage), (call.Tool, call.Ok, call.Usage));
	}

	[Fact]
	public async Task CallConnector_AFailureAfterATurnEndsWithItsUsage_AndTheUsageIsStillLogged() {
		using var store = NewStore();
		var connectors = new ScriptedConnectors(new ConnectorCallFailure {
			Detail = "The helper model did not call the tool: no.",
			Usage = SpentUsage,
			Cold = true,
			Provider = "claude-acp",
		});
		await using var server = TestMcp.Server(Token, FakeDiffPresenter.AlwaysKeep(), [_dir.Path], store, connectors: connectors);
		server.Start();
		var log = new RecordingCallLog();
		await using var grant = server.CreateScriptGrant(new ScriptCaller(log, NoStructuredAgentBlocks.Instance));

		using var result = await CallToolAsync(server, grant.Credential.Token, "callConnector",
			"""{"tool":"mcp__x__guide","arguments":{},"timeLimitSeconds":30}""");

		Assert.True(result.RootElement.GetProperty("result").GetProperty("isError").GetBoolean());
		string[] text = ToolText(result).Split('\n');
		Assert.Equal("The helper model did not call the tool: no.", text[0]);
		Assert.Equal(27607, JsonDocument.Parse(text[1]).RootElement.GetProperty("usage").GetProperty("totalTokens").GetInt64());
		Assert.Equal((false, LoggedUsage), (log.Calls.Single().Ok, log.Calls.Single().Usage));
	}

	[Fact]
	public async Task CallConnector_RequiresEveryArgument() {
		using var store = NewStore();
		var connectors = new ScriptedConnectors(new ConnectorCallFailure { Detail = "unused", Usage = null, Cold = false });
		await using var server = TestMcp.Server(Token, FakeDiffPresenter.AlwaysKeep(), [_dir.Path], store, connectors: connectors);
		server.Start();

		using var result = await CallToolAsync(server, Token, "callConnector", """{"tool":"mcp__x__guide","arguments":{}}""");
		using var tooLong = await CallToolAsync(server, Token, "callConnector", """{"tool":"mcp__x__guide","arguments":{},"timeLimitSeconds":4294968}""");

		Assert.All(new[] { result, tooLong }, refused => Assert.Equal(
			"callConnector requires 'tool', an 'arguments' object and 'timeLimitSeconds' (whole seconds, from 1 to 4294967).", ToolText(refused)));
		Assert.Empty(connectors.Requests);
	}

	[Fact]
	public async Task ListConnectors_ReportsEachConnectorWithItsToolPrefix() {
		using var store = NewStore();
		var connectors = new ScriptedConnectors(new ConnectorCallFailure { Detail = "unused", Usage = null, Cold = false });
		await using var server = TestMcp.Server(Token, FakeDiffPresenter.AlwaysKeep(), [_dir.Path], store, connectors: connectors);
		server.Start();

		using var result = await CallToolAsync(server, Token, "listConnectors", """{"timeLimitSeconds":10}""");

		Assert.Equal(
			"""{"connectors":[{"name":"claude.ai Gmail","state":"needsAuthentication","detail":"","toolPrefix":"mcp__claude_ai_Gmail__"}]}""",
			ToolText(result));
		Assert.Equal([TimeSpan.FromSeconds(10)], connectors.Listings);
	}

	[Fact]
	public async Task ListConnectors_RequiresATimeLimit() {
		using var store = NewStore();
		var connectors = new ScriptedConnectors(new ConnectorCallFailure { Detail = "unused", Usage = null, Cold = false });
		await using var server = TestMcp.Server(Token, FakeDiffPresenter.AlwaysKeep(), [_dir.Path], store, connectors: connectors);
		server.Start();

		using var result = await CallToolAsync(server, Token, "listConnectors", "{}");

		Assert.Equal("listConnectors requires 'timeLimitSeconds' (whole seconds, from 1 to 4294967).", ToolText(result));
		Assert.Empty(connectors.Listings);
	}

	private sealed class ScriptedConnectors(ConnectorCallOutcome outcome) : IConnectorCalls {
		public List<ConnectorCallRequest> Requests { get; } = [];

		public Task<ConnectorCallOutcome> CallAsync(ConnectorCallRequest request, CancellationToken ct) {
			Requests.Add(request);
			return Task.FromResult(outcome);
		}

		public List<TimeSpan> Listings { get; } = [];

		public Task<IReadOnlyList<ConnectorServer>> ListAsync(TimeSpan timeLimit, CancellationToken ct) {
			Listings.Add(timeLimit);
			return Task.FromResult<IReadOnlyList<ConnectorServer>>([
				new ConnectorServer("claude.ai Gmail", ConnectorState.NeedsAuthentication, "", "mcp__claude_ai_Gmail__"),
			]);
		}
	}
}
