using System.Text.Json;
using Weavie.Core.Configuration;
using Weavie.Core.Sessions;
using Xunit;

namespace Weavie.Hosting.Tests;

/// <summary>
/// The agent default provider (<c>agent.defaultProvider</c>) is the single source of truth for the New Session
/// prompt's preselection: it's injected into the page at bootstrap, and a <c>set-agent-default</c> from the
/// prompt updates it and re-pushes the resolved value so the next prompt tracks it. Requires <c>git</c> on PATH.
/// </summary>
[Collection(TestCollections.HostIntegration)]
public sealed class HostCoreAgentDefaultTests {
	[Fact]
	public async Task Bootstrap_InjectsTheDefaultProvider() {
		await using var host = await TestHost.StartAsync();

		string bootstrap = host.Core.BuildBootstrap();
		Assert.Contains("window.__WEAVIE_AGENT__ = {\"defaultProvider\":\"claude\",\"providers\":[", bootstrap);
		Assert.Contains("\"id\":\"claude\",\"name\":\"Claude Code\"", bootstrap);
	}

	[Theory]
	[InlineData(AgentSettings.FindingPreviewLines, 4)]
	[InlineData(AgentSettings.FindingPreviewLines, -1)]
	[InlineData(AgentSettings.PlaybackWordsPerMinute, 150)]
	[InlineData(AgentSettings.PlaybackWordsPerMinute, 1200)]
	public async Task AgentDisplay_RejectsANumberOutOfRange(string key, int value) {
		await using var host = await TestHost.StartAsync();
		Assert.Throws<SettingValidationException>(() => host.Settings.Set(key, JsonSerializer.SerializeToElement(value)));
	}

	[Fact]
	public async Task AgentDisplay_IsInjectedSentInTheHelloAndRepushedOnChange() {
		await using var host = await TestHost.StartAsync();
		const string defaults = "{\"replyStartOffset\":0.5,\"thoughtDisplay\":\"collapsed\",\"progressDisplay\":\"folded\",\"foldWorkflowStages\":true,\"tableView\":\"reading\",\"findingPreviewLines\":1,\"findingCollapseOtherPoints\":true,\"playbackWordsPerMinute\":600}";
		Assert.Contains($"window.__WEAVIE_AGENT_DISPLAY__ = {defaults};", host.Core.BuildBootstrap());
		var hello = await host.HostRequestAsync<JsonElement>("connection", "hello", new { });
		Assert.Equal(defaults, hello.GetProperty("home").GetProperty("deviceSettings").GetProperty("agentDisplay").GetRawText());
		Assert.False(hello.GetProperty("agentDefaults").TryGetProperty("thoughtDisplay", out _));

		(string Key, string Property, object Value)[] changes = [
			(AgentSettings.ReplyStartOffset, "replyStartOffset", 0.25),
			(AgentSettings.ThoughtDisplay, "thoughtDisplay", "all"),
			(AgentSettings.ProgressDisplay, "progressDisplay", "all"),
			(AgentSettings.FoldWorkflowStages, "foldWorkflowStages", false),
			(AgentSettings.TableView, "tableView", "sheet"),
			(AgentSettings.FindingPreviewLines, "findingPreviewLines", 2),
			(AgentSettings.FindingCollapseOtherPoints, "findingCollapseOtherPoints", false),
			(AgentSettings.PlaybackWordsPerMinute, "playbackWordsPerMinute", 700),
		];
		foreach (var (key, property, value) in changes) {
			host.Bridge.Clear();
			host.Settings.Set(key, JsonSerializer.SerializeToElement(value));
			var push = host.Bridge.LastEvent("settings", "agentDisplay");
			Assert.Equal(JsonSerializer.Serialize(value), push!.Value.GetProperty(property).GetRawText());
			Assert.False(host.Bridge.LastEvent("settings", "agent-defaults").HasValue);
		}

		hello = await host.HostRequestAsync<JsonElement>("connection", "hello", new { });
		Assert.Equal("all", hello.GetProperty("home").GetProperty("deviceSettings").GetProperty("agentDisplay").GetProperty("thoughtDisplay").GetString());
	}

	[Theory]
	[InlineData(AgentSettings.ThoughtDisplay)]
	[InlineData(AgentSettings.ProgressDisplay)]
	[InlineData(AgentSettings.TableView)]
	public async Task AgentDisplay_RejectsAnUnknownChoice(string key) {
		await using var host = await TestHost.StartAsync();
		Assert.Throws<SettingValidationException>(() => host.Settings.Set(key, JsonSerializer.SerializeToElement("guessed-replies")));
	}

	[Fact]
	public async Task SetAgentDefault_UpdatesAndRepushes() {
		await using var host = await TestHost.StartAsync();
		host.Bridge.Clear();

		var response = await host.HostRequestAsync<JsonElement>(
			"agentDefaults", "setProvider", new { providerId = "structured" });

		var push = host.Bridge.LastEvent("settings", "agent-defaults");
		Assert.True(push.HasValue);
		Assert.Equal("structured", push!.Value.GetProperty("defaultProvider").GetString());
		Assert.Equal("structured", response.GetProperty("defaultProvider").GetString());
	}

	[Fact]
	public async Task SetAgentDefault_CurrentProvider_DoesNotRepush() {
		await using var host = await TestHost.StartAsync(); // ships defaulting to claude
		host.Bridge.Clear();

		var response = await host.HostRequestAsync<JsonElement>(
			"agentDefaults", "setProvider", new { providerId = "claude" });

		Assert.False(host.Bridge.LastEvent("settings", "agent-defaults").HasValue);
		Assert.Equal("claude", response.GetProperty("defaultProvider").GetString());
	}

	[Fact]
	public async Task SetAgentDefault_UnknownProvider_IsIgnored() {
		await using var host = await TestHost.StartAsync();
		host.Bridge.Clear();

		var response = await host.HostRequestAsync<JsonElement>(
			"agentDefaults", "setProvider", new { providerId = "ghost" });

		Assert.False(host.Bridge.LastEvent("settings", "agent-defaults").HasValue);
		Assert.Equal("claude", response.GetProperty("defaultProvider").GetString());
	}

	[Fact]
	public async Task CreatingSession_RemembersItsProvider() {
		await using var host = await TestHost.StartAsync();

		var result = await host.CreateSessionAsync(new NewSessionRequest {
			Branch = "remember-structured",
			Base = "main",
			AgentProviderId = "structured",
		});

		Assert.True(result.Ok);
		Assert.Contains("window.__WEAVIE_AGENT__ = {\"defaultProvider\":\"structured\"", host.Core.BuildBootstrap());
	}
}
