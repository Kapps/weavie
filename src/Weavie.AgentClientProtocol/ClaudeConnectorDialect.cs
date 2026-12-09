using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Weavie.Core.Connectors;
using Weavie.Core.Json;

namespace Weavie.AgentClientProtocol;

/// <summary>
/// The Claude adapter: <c>/mcp</c> answers the connectors' status as Markdown with no model turn, a connector's tools
/// are named <c>mcp__{server}__{tool}</c> with the server's non-word characters as <c>_</c>, its tool calls and
/// permission requests carry the full tool name in <c>_meta.claudeCode.toolName</c>, and <c>ToolSearch</c> loads a
/// deferred connector tool. A session's <c>_meta.claudeCode.options</c> reach the Claude Code SDK; empty
/// <c>settingSources</c> leave out every settings file and its permission rules, while claude.ai connectors still load.
/// </summary>
internal sealed partial class ClaudeConnectorDialect : IConnectorDialect {
	public const string AgentName = "@agentclientprotocol/claude-agent-acp";
	private const string NoServers = "No MCP servers are configured.";

	public static ClaudeConnectorDialect Instance { get; } = new();

	public string GateModeId => "default";

	public JsonObject SessionMeta() => new() {
		["claudeCode"] = new JsonObject { ["options"] = new JsonObject { ["settingSources"] = new JsonArray() } },
	};

	public TimeSpan CacheLifetime => TimeSpan.FromHours(1);

	public async Task<IReadOnlyList<ConnectorServer>> StatusAsync(AcpConnectorSession session, CancellationToken ct) =>
		Parse(await session.ReadStatusAsync("/mcp", ct).ConfigureAwait(false));

	public string? ToolName(JsonElement toolCall) =>
		toolCall.ValueKind == JsonValueKind.Object && toolCall.TryGetProperty("_meta", out var meta) && meta.TryGetProperty("claudeCode", out var claude)
			? claude.GetStringOrNull("toolName")
			: null;

	public bool IsToolLookup(string tool) => tool == "ToolSearch";

	/// <summary>Reads the adapter's <c>/mcp</c> list: one group per state, and the disabled servers on one line.</summary>
	internal static IReadOnlyList<ConnectorServer> Parse(string status) {
		string text = status.Trim();
		if (text == NoServers) return [];
		string[] blocks = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split("\n\n");
		if (!blocks[0].StartsWith("**MCP servers:**", StringComparison.Ordinal)) {
			throw new AcpProtocolException($"The agent's connector status is not a server list: {Shorten(text)}");
		}
		var servers = new List<ConnectorServer>();
		foreach (string block in blocks.Skip(1)) {
			string[] lines = block.Split('\n');
			if (lines[0].StartsWith("**Disabled:**", StringComparison.Ordinal)) {
				servers.AddRange(Spans().Matches(lines[0]).Select(span => Server(span, ConnectorState.Disabled, "")));
			} else if (lines[0].StartsWith("**", StringComparison.Ordinal) && lines[0].EndsWith("**", StringComparison.Ordinal)) {
				var state = State(lines[0][2..^2]);
				foreach (string line in lines.Skip(1)) {
					var span = Spans().Match(line);
					if (!line.StartsWith("- ", StringComparison.Ordinal) || !span.Success || span.Index != 2) {
						throw new AcpProtocolException($"The agent's connector status has an unreadable line: {line}");
					}
					string rest = line[(span.Index + span.Length)..];
					servers.Add(Server(span, state, rest.StartsWith(": ", StringComparison.Ordinal) ? Unescape(rest[2..]) : ""));
				}
			}
		}
		return servers;
	}

	private static ConnectorState State(string title) => title switch {
		"Connected" => ConnectorState.Connected,
		"Connecting" => ConnectorState.Connecting,
		"Needs authentication" => ConnectorState.NeedsAuthentication,
		"Failed" => ConnectorState.Failed,
		_ => throw new AcpProtocolException($"The agent reports an unknown connector state '{title}'."),
	};

	private static ConnectorServer Server(Match span, ConnectorState state, string detail) {
		string name = span.Groups["name"].Value;
		if (name.Length > 1 && name[0] == ' ' && name[^1] == ' ') name = name[1..^1];
		return new ConnectorServer(name, state, detail, $"mcp__{NonWord().Replace(name, "_")}__");
	}

	private static string Unescape(string text) => Escaped().Replace(text, "$1");

	private static string Shorten(string text) => text.Length > 200 ? text[..200] + "…" : text;

	[GeneratedRegex("(?<fence>`+)(?<name>.+?)\\k<fence>(?!`)")]
	private static partial Regex Spans();

	[GeneratedRegex("[^A-Za-z0-9_-]")]
	private static partial Regex NonWord();

	[GeneratedRegex("\\\\([\\\\`*_\\[\\]<>|])")]
	private static partial Regex Escaped();
}
