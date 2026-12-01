using Weavie.AgentClientProtocol;
using Weavie.Core.Connectors;
using Xunit;

namespace Weavie.Hosting.Tests;

public sealed class ClaudeConnectorDialectTests {
	[Fact]
	public void ReadsEveryGroupOfTheAdaptersStatusList() {
		const string status = """
			**MCP servers:** 5 (1 failed, 1 needs authentication, 1 connecting, 1 connected, 1 disabled)

			**Failed**
			- `local db`: connect ECONNREFUSED \_x

			**Needs authentication**
			- `claude.ai Gmail`

			**Connecting**
			- `claude.ai Google Drive`

			**Connected**
			- `claude.ai Claude Docs`: 9 tools

			**Disabled:** `old`

			Run `/mcp reconnect <server>` to reconnect one server, or `/mcp reconnect` to reconnect every server that is not connected and not disabled.
			""";

		Assert.Equal([
			new ConnectorServer("local db", ConnectorState.Failed, "connect ECONNREFUSED _x", "mcp__local_db__"),
			new ConnectorServer("claude.ai Gmail", ConnectorState.NeedsAuthentication, "", "mcp__claude_ai_Gmail__"),
			new ConnectorServer("claude.ai Google Drive", ConnectorState.Connecting, "", "mcp__claude_ai_Google_Drive__"),
			new ConnectorServer("claude.ai Claude Docs", ConnectorState.Connected, "9 tools", "mcp__claude_ai_Claude_Docs__"),
			new ConnectorServer("old", ConnectorState.Disabled, "", "mcp__old__"),
		], ClaudeConnectorDialect.Parse(status));
	}

	[Fact]
	public void ReadsNoServers() => Assert.Empty(ClaudeConnectorDialect.Parse("No MCP servers are configured."));

	[Fact]
	public void RefusesTextThatIsNotTheList() =>
		Assert.Throws<AcpProtocolException>(() => ClaudeConnectorDialect.Parse("MCP servers: 2"));
}
