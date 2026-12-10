using System.Text.Json;
using System.Text.Json.Nodes;
using Weavie.AgentClientProtocol;
using Weavie.Core.Connectors;
using Weavie.Core.Usage;
using Xunit;

namespace Weavie.Hosting.Tests;

public sealed class AcpPromptAccountingTests {
	[Fact]
	public async Task CostsNeedAFreshReadingAndContinuousCurrencyAndOwnership() {
		var prompt = new AcpPrompt();
		var endpoint = new Endpoint(prompt);
		var source = new ModelSource("provider", "model");
		Task<AcpPromptResult> Send(bool fresh, string cost) {
			endpoint.Update = cost;
			return prompt.SendAsync(endpoint, [], ModelDispatch.Workspace, source, fresh, CancellationToken.None);
		}
		Assert.Equal(new ConnectorCost(0.12m, "USD"), (await Send(true, """{"cost":{"amount":0.12,"currency":"USD"}}""")).Report.Cost);
		Assert.Equal(new ConnectorCost(0.05m, "USD"), (await Send(false, """{"cost":{"amount":0.17,"currency":"USD"}}""")).Report.Cost);
		Assert.Null((await Send(false, "{}")).Report.Cost);
		Assert.Null((await Send(false, """{"cost":{"amount":0.28,"currency":"USD"}}""")).Report.Cost);
		Assert.Null((await Send(false, """{"cost":{"amount":0.5,"currency":"credits"}}""")).Report.Cost);
		Assert.Null((await Send(false, """{"cost":{"amount":0.0,"currency":"credits"}}""")).Report.Cost);
		Assert.Equal(new ConnectorCost(0m, "credits"), (await Send(false, """{"cost":{"amount":0.0,"currency":"credits"}}""")).Report.Cost);
	}

	[Fact]
	public async Task ConcurrentBackgroundWorkBreaksThePriceBaseline() {
		var prompt = new AcpPrompt();
		var endpoint = new Endpoint(prompt) { Update = """{"cost":{"amount":20,"currency":"credits"}}""" };
		var source = new ModelSource("agent", null);
		using var child = JsonDocument.Parse("""{"subagentSessionId":"helper"}""");
		prompt.ObserveBackground("subagent_spawned", child.RootElement);
		Assert.Null((await prompt.SendAsync(endpoint, [], ModelDispatch.Workspace, source, true, CancellationToken.None)).Report.Cost);
		prompt.ObserveBackground("subagent_state_update", child.RootElement);
		Assert.Null((await prompt.SendAsync(endpoint, [], ModelDispatch.Workspace, source, false, CancellationToken.None)).Report.Cost);
		endpoint.Update = """{"cost":{"amount":22,"currency":"credits"}}""";
		Assert.Equal(new ConnectorCost(2m, "credits"), (await prompt.SendAsync(endpoint, [], ModelDispatch.Workspace, source, false, CancellationToken.None)).Report.Cost);
	}

	[Fact]
	public void ExplicitTotalKeepsCacheAndReasoningFromBeingAddedTwice() {
		using var receipt = JsonDocument.Parse("""{"usage":{"totalTokens":1000,"inputTokens":800,"cachedReadTokens":300,"outputTokens":200,"thoughtTokens":50}}""");
		var tokens = Assert.IsType<Core.Inference.InferenceUsage>(AcpUsage.Read(receipt.RootElement));
		Assert.Equal(1000, tokens.TotalTokens);
		Assert.Equal(300, tokens.CachedInputTokens);
		Assert.Equal(50, tokens.ThoughtTokens);
		Assert.Null(tokens.CachedWriteTokens);
	}

	private sealed class Endpoint(AcpPrompt prompt) : IAcpSessionRequests {
		internal string Update { get; set; } = "{}";
		public Task<JsonElement> RequestAsync(string method, JsonObject parameters, CancellationToken ct) {
			using var update = JsonDocument.Parse(Update);
			prompt.Observe(update.RootElement);
			using var response = JsonDocument.Parse("""{"stopReason":"end_turn","usage":{"totalTokens":0}}""");
			return Task.FromResult(response.RootElement.Clone());
		}
	}
}
