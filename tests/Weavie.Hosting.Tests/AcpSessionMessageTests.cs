using System.Text.Json;
using Weavie.Core.Agents;
using Weavie.Core.Mcp;
using Weavie.Hosting.Agents;
using Weavie.Hosting.Messaging;
using Xunit;

namespace Weavie.Hosting.Tests;

public sealed class AcpSessionMessageTests {
	[Fact]
	public Task ASessionMessageShowsItsSenderAndTellsOnlyTheAgentHowToReply() =>
		AssertOriginAsync(new AgentTurnOrigin.Session("feat/other", "Other"), "mcp__weavie__messageSession to id \"feat/other\"");

	[Fact]
	public Task AScriptWakeShowsItsScriptsAndTellsOnlyTheAgentItIsScriptData() =>
		AssertOriginAsync(new AgentTurnOrigin.Script(["ci", "deploy"]), "armed scripts \"ci, deploy\" running in this session, not typed by the user");

	[Fact]
	public void TheQueueAndPaneWiresCarryEachOriginByKind() {
		var script = AgentTurnSubmission.Prompt("red") with { Origin = new AgentTurnOrigin.Script(["ci", "deploy"]) };
		var queued = JsonSerializer.SerializeToElement(
			AgentQueueProtocol.Message([AgentTurnSubmission.Prompt("mine"), script]), WireJson.Default.AgentQueueMessage).GetProperty("queued");
		var shown = JsonSerializer.SerializeToElement(
			AgentPaneProtocol.Message(new(1, 1, 1, new AgentPaneMessage { Type = "user-message", ProviderId = "acp", Text = "red", Origin = script.Origin })),
			WireJson.Default.AgentPaneWire);

		Assert.Equal("""{"kind":"user"}""", queued[0].GetProperty("origin").GetRawText());
		Assert.Equal("""{"kind":"script","names":["ci","deploy"]}""", queued[1].GetProperty("origin").GetRawText());
		Assert.Equal(queued[1].GetProperty("origin").GetRawText(), shown.GetProperty("origin").GetRawText());
	}

	private static async Task AssertOriginAsync(AgentTurnOrigin origin, string guidanceText) {
		await using var fixture = AcpAgentSessionFixture.CreateWithEmbeddedContext(false);
		await fixture.StartAsync();

		fixture.Session.Submit(AgentTurnSubmission.Prompt("ping") with { Origin = origin });
		await fixture.WaitForMessageAsync(message => message.Type == "turn-completed");

		var prompt = Assert.Single(AcpPromptAssertions.Read(fixture));
		var guidance = Assert.Single(AcpPromptAssertions.Blocks(prompt),
			block => block.GetProperty("text").GetString() == EmbeddedAgentGuidance.TurnOrigin(origin));
		Assert.Contains(guidanceText, guidance.GetProperty("text").GetString(), StringComparison.Ordinal);
		Assert.Equal("assistant", Assert.Single(guidance.GetProperty("annotations").GetProperty("audience").EnumerateArray()).GetString());
		Assert.Contains(AcpPromptAssertions.Blocks(prompt), block => block.GetProperty("text").GetString() == "ping");
		var shown = Assert.Single(fixture.Messages, message => message.Type == "user-message");
		Assert.Equal(("ping", origin), (shown.Text, shown.Origin));
	}
}
