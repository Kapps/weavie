using System.Text.Json;
using Weavie.Core.Agents;
using Weavie.Core.Configuration;
using Weavie.Core.FileSystem;
using Weavie.Core.Mcp;
using Xunit;

namespace Weavie.Core.Tests;

public sealed partial class RegistryMcpTests {
	[Fact]
	public async Task BlockToolsAreListedOnlyToAConversationThatCanShowThem_AndStageTheirOperation() {
		using var store = NewStore();
		await using var server = TestMcp.Server(Token, FakeDiffPresenter.AlwaysKeep(), [_dir.Path], store);
		server.Start();
		await using var pane = server.CreateGrant(() => null);
		pane.Blocks.Bind(_ => null, _ => null);
		await using var other = server.CreateGrant(() => null);

		Assert.Contains("\"showBlock\"", await ListAsync(server, pane.Credential.Token), StringComparison.Ordinal);
		Assert.DoesNotContain("\"showBlock\"", await ListAsync(server, other.Credential.Token), StringComparison.Ordinal);
		Assert.DoesNotContain("\"showBlock\"", await ListAsync(server, Token), StringComparison.Ordinal);
		using (var tools = JsonDocument.Parse(await ListAsync(server, pane.Credential.Token))) {
			JsonElement[] listed = [.. tools.RootElement.GetProperty("result").GetProperty("tools").EnumerateArray()];
			var update = listed.Single(tool => tool.GetProperty("name").GetString() == "updateBlock");
			var append = update.GetProperty("inputSchema").GetProperty("properties").GetProperty("append");
			Assert.Equal(["keep"], append.GetProperty("required").EnumerateArray().Select(name => name.GetString()));
			Assert.Equal(["showBlock"], listed
				.Where(tool => tool.TryGetProperty("_meta", out var meta) && meta.GetProperty("anthropic/alwaysLoad").GetBoolean())
				.Select(tool => tool.GetProperty("name").GetString()));
		}

		using var shown = await CallBlockAsync(server, pane.Credential.Token,
			"""{"id":"p95","title":"p95","table":{"columns":[{"name":"n","type":"number"}],"rows":[["7"]]}}""");
		string text = ToolText(shown);
		Assert.StartsWith("weavie-block:", text, StringComparison.Ordinal);
		var operation = Assert.IsType<AgentBlockOperation.Show>(pane.Blocks.Take(text, null));
		Assert.Equal(7, operation.Block.Table!.Rows[0][0].Number);

		using var unbound = await CallBlockAsync(server, other.Credential.Token, """{"id":"p95","title":"p95","table":{"columns":[],"rows":[]}}""");
		Assert.True(unbound.RootElement.GetProperty("result").GetProperty("isError").GetBoolean());
		using var invalid = await CallBlockAsync(server, pane.Credential.Token, """{"id":"p95","title":"p95","chart":{"kind":"pie"}}""");
		Assert.Contains("Invalid showBlock arguments", ToolText(invalid), StringComparison.Ordinal);
	}

	[Fact]
	public async Task PinFinding_ListsAndRequiresSay_OnlyWithPlainLanguageFindingsOn_AsTheCallerListedIt() {
		using var store = NewStore();
		await using var server = TestMcp.Server(Token, FakeDiffPresenter.AlwaysKeep(), [_dir.Path], store);
		server.Start();
		await using var pane = server.CreateGrant(() => null);
		pane.Blocks.Bind(_ => null, _ => null);
		async Task<(string[] Properties, string[] Required, int Depth)> Schema() {
			using var tools = JsonDocument.Parse(await ListAsync(server, pane.Credential.Token));
			var schema = tools.RootElement.GetProperty("result").GetProperty("tools").EnumerateArray()
				.Single(tool => tool.GetProperty("name").GetString() == "pinFinding").GetProperty("inputSchema");
			int depth = 0;
			for (var points = schema.GetProperty("properties").GetProperty("points"); ; depth++) {
				if (!points.GetProperty("items").GetProperty("properties").TryGetProperty("points", out var deeper)) break;
				points = deeper;
			}
			return ([.. schema.GetProperty("properties").EnumerateObject().Select(property => property.Name)],
				[.. schema.GetProperty("required").EnumerateArray().Select(name => name.GetString()!)], depth + 1);
		}
		const string plain = """{"id":"a","title":"It races.","points":[{"head":"Where","text":"In the save path.","mark":"gap"}]}""";

		var (offProperties, offRequired, offDepth) = await Schema();
		using var keptOff = await CallToolAsync(server, pane.Credential.Token, "pinFinding", plain);
		using var saidOff = await CallToolAsync(server, pane.Credential.Token, "pinFinding", """{"id":"b","title":"It races.","say":"Two saves can overlap."}""");
		store.Set(AgentSettings.PlainLanguageFindings, JsonDocument.Parse("true").RootElement);
		// The running agent was given the tool without 'say', so its pins are still checked against that one.
		using var stillOff = await CallToolAsync(server, pane.Credential.Token, "pinFinding", plain.Replace("\"id\":\"a\"", "\"id\":\"c\"", StringComparison.Ordinal));
		var (onProperties, onRequired, _) = await Schema();
		using var refused = await CallToolAsync(server, pane.Credential.Token, "pinFinding", plain);

		Assert.DoesNotContain("say", offProperties);
		Assert.Equal(["id", "title"], offRequired);
		Assert.Equal(AgentBlockLimits.FindingDepth, offDepth);
		Assert.Contains("points", offProperties);
		var kept = Assert.IsType<AgentBlockOperation.Pin>(pane.Blocks.Take(ToolText(keptOff), null));
		Assert.Equal(("Where", "gap"), (kept.Block.Finding!.Points![0].Head, kept.Block.Finding.Points[0].Mark));
		Assert.Equal("Two saves can overlap.", Assert.IsType<AgentBlockOperation.Pin>(pane.Blocks.Take(ToolText(saidOff), null)).Block.Finding!.Say);
		Assert.Contains("say", onProperties);
		Assert.Equal(["id", "title", "say"], onRequired);
		Assert.False(stillOff.RootElement.GetProperty("result").TryGetProperty("isError", out var stillError) && stillError.GetBoolean());
		Assert.True(refused.RootElement.GetProperty("result").GetProperty("isError").GetBoolean());
		Assert.Contains("pinFinding requires 'say': the finding in a few plain spoken sentences.", ToolText(refused), StringComparison.Ordinal);
	}

	[Fact]
	public async Task PinFinding_TellsTheAgentNotToRestateIt_AndSaysWhenItReplaced() {
		using var store = NewStore();
		await using var server = TestMcp.Server(Token, FakeDiffPresenter.AlwaysKeep(), [_dir.Path], store);
		server.Start();
		await using var pane = server.CreateGrant(() => null);
		var pinned = new AgentBlock { Id = "old", Title = "Old", Finding = new() };
		pane.Blocks.Bind(id => id == "old" ? pinned : null, _ => null);
		Assert.Contains("\"pinFinding\"", await ListAsync(server, pane.Credential.Token), StringComparison.Ordinal);
		Assert.DoesNotContain("\"pinFinding\"", await ListAsync(server, Token), StringComparison.Ordinal);

		using var first = await CallToolAsync(server, pane.Credential.Token, "pinFinding", $$"""{"id":"new","title":" It races. ","detail":"{{new string('x', 5000)}}"}""");
		using var again = await CallToolAsync(server, pane.Credential.Token, "pinFinding", """{"id":"old","title":"It does not race.","change":"A lock was there all along."}""");

		Assert.EndsWith(" Finding 'new' is pinned. To cite it in a reply, write `new` including the backticks.", ToolText(first), StringComparison.Ordinal);
		Assert.EndsWith("Finding 'old' is replaced, and the user is shown what changed. To cite it in a reply, write `old` including the backticks.", ToolText(again), StringComparison.Ordinal);
		var pin = Assert.IsType<AgentBlockOperation.Pin>(pane.Blocks.Take(ToolText(first), null));
		Assert.Equal(("It races.", 5000), (pin.Block.Title, pin.Block.Finding!.Detail!.Length));
	}

	[Fact]
	public async Task PinFinding_TakesACallPathChartAndTable_AndRefusesAFrameItsLineDoesNotHold() {
		using var store = NewStore();
		File.WriteAllText(Path.Combine(_dir.Path, "A.cs"), "class A {\n\tvoid Run() {\n\t\tStart();\n\t}\n}\n");
		var files = new WalkthroughCapture(new LocalFileSystem(), _dir.Path, _ => false);
		await using var server = TestMcp.Server(Token, FakeDiffPresenter.AlwaysKeep(), [_dir.Path], store, walkthroughs: files);
		server.Start();
		await using var pane = server.CreateGrant(() => null);
		pane.Blocks.Bind(_ => null, _ => null);
		using (var tools = JsonDocument.Parse(await ListAsync(server, pane.Credential.Token))) {
			var schema = tools.RootElement.GetProperty("result").GetProperty("tools").EnumerateArray()
				.Single(tool => tool.GetProperty("name").GetString() == "pinFinding").GetProperty("inputSchema").GetProperty("properties");
			Assert.Equal(["id", "title", "points", "detail", "change", "path", "chart", "table"], schema.EnumerateObject().Select(property => property.Name));
			Assert.Equal(["kind", "x", "series"], schema.GetProperty("chart").GetProperty("required").EnumerateArray().Select(name => name.GetString()));
		}

		const string call = """
			{"id":"cause","title":"It starts late.","path":{"frames":[
			 {"path":"A.cs","line":2,"token":"Run","text":"The entry."},{"path":"A.cs","line":3,"token":"Start","text":"It starts here."}]}}
			""";
		using var pinned = await CallToolAsync(server, pane.Credential.Token, "pinFinding", call);
		using var wrong = await CallToolAsync(server, pane.Credential.Token, "pinFinding", call.Replace("\"line\":3", "\"line\":4", StringComparison.Ordinal));

		var frame = Assert.IsType<AgentBlockOperation.Pin>(pane.Blocks.Take(ToolText(pinned), null)).Block.Finding!.Path!.Frames[1];
		Assert.Equal((1, true), (frame.From, frame.Code!.Contains("\t\tStart();", StringComparison.Ordinal)));
		Assert.True(wrong.RootElement.GetProperty("result").GetProperty("isError").GetBoolean());
		Assert.Equal("path.frames[1]: line 4 of 'A.cs' does not contain 'Start'. Line 4 is \"}\". 'Start' is on line 3.", ToolText(wrong));
	}

	[Fact]
	public async Task ShowBlock_SaysWhetherItCreatedOrJoinedADashboard() {
		using var store = NewStore();
		await using var server = TestMcp.Server(Token, FakeDiffPresenter.AlwaysKeep(), [_dir.Path], store);
		server.Start();
		await using var pane = server.CreateGrant(() => null);
		pane.Blocks.Bind(_ => null, id => id == "saved" ? new AgentPaneMessage { Type = "item-completed", ProviderId = "p", Summary = "Saved title" } : null);
		const string table = "\"table\":{\"columns\":[{\"name\":\"n\",\"type\":\"number\"}],\"rows\":[]}";

		using var created = await CallBlockAsync(server, pane.Credential.Token, $$"""{"id":"a","title":"a","dashboard":{"id":"rollout","title":"Rollout"},{{table}}}""");
		Assert.Contains("Created dashboard 'rollout' (\"Rollout\") with it.", ToolText(created), StringComparison.Ordinal);
		using var staged = await CallBlockAsync(server, pane.Credential.Token, $$"""{"id":"b","title":"b","dashboard":{"id":"rollout","title":"Other"},{{table}}}""");
		Assert.Contains("Added to dashboard 'rollout' (\"Rollout\").", ToolText(staged), StringComparison.Ordinal);
		using var saved = await CallBlockAsync(server, pane.Credential.Token, $$"""{"id":"c","title":"c","dashboard":{"id":"saved","title":"New"},{{table}}}""");
		Assert.Contains("Added to dashboard 'saved' (\"Saved title\").", ToolText(saved), StringComparison.Ordinal);
	}

	[Fact]
	public async Task OpenDashboard_OpensTheCallersOwnDashboard() {
		using var store = NewStore();
		var presenter = FakeDiffPresenter.AlwaysKeep();
		await using var server = TestMcp.Server(Token, presenter, [_dir.Path], store);
		server.Start();
		await using var pane = server.CreateGrant(() => null);
		pane.Blocks.Bind(_ => null, id => id == "rollout"
			? new AgentPaneMessage { Type = "item-completed", ProviderId = "p", ConversationId = "side", Summary = "Rollout" }
			: null);

		using var opened = await CallToolAsync(server, pane.Credential.Token, "openDashboard", """{"id":"rollout"}""");
		Assert.Equal("Dashboard 'rollout' (\"Rollout\") is open in an editor tab.", ToolText(opened));
		Assert.Equal(("dashboard:rollout@side", "dashboard", false), Assert.Single(presenter.OpenedTabs));
		using var focused = await CallToolAsync(server, pane.Credential.Token, "openDashboard", """{"id":"rollout","focus":"true"}""");
		Assert.True(presenter.OpenedTabs[^1].Focus);
		using var missing = await CallToolAsync(server, pane.Credential.Token, "openDashboard", """{"id":"other"}""");
		Assert.Contains("does not exist in this conversation", ToolText(missing), StringComparison.Ordinal);
		await using var unbound = server.CreateGrant(() => null);
		using var refused = await CallToolAsync(server, unbound.Credential.Token, "openDashboard", """{"id":"rollout"}""");
		Assert.True(refused.RootElement.GetProperty("result").GetProperty("isError").GetBoolean());
		Assert.Equal(2, presenter.OpenedTabs.Count);
	}

	private static async Task<string> ListAsync(McpServer server, string token) {
		using var response = await PostHttpAsync(server.Port, Request(1, "tools/list", "{}"), token);
		using var document = await TestMcp.ReadResponseAsync(response);
		return document.RootElement.GetRawText();
	}

	[Fact]
	public async Task AScriptCredentialsBlockCalls_ApplyAtOnce_WithNoToken_AndAreRefusedWhileTheConversationRestarts() {
		using var store = NewStore();
		await using var server = TestMcp.Server(Token, FakeDiffPresenter.AlwaysKeep(), [_dir.Path], store);
		server.Start();
		var blocks = new AppliedBlocks();
		await using var direct = server.CreateScriptGrant(new ScriptCaller(ConversationCallLog.Instance, blocks));
		const string table = """ "table":{"columns":[{"name":"n","type":"number"}],"rows":[["7"]]}""";

		using var shown = await CallBlockAsync(server, direct.Credential.Token, $$"""{"id":"p95","title":"p95",{{table}}}""");
		using var updated = await CallToolAsync(server, direct.Credential.Token, "updateBlock", """{"id":"p95","append":{"rows":[["8"]],"keep":5}}""");
		using var pinned = await CallToolAsync(server, direct.Credential.Token, "pinFinding", """{"id":"cause","title":"It races."}""");
		blocks.Restarting = true;
		using var refused = await CallBlockAsync(server, direct.Credential.Token, $$"""{"id":"late","title":"late",{{table}}}""");

		Assert.Equal(["Block 'p95' is shown.", "Block 'p95' is updated.", "Finding 'cause' is pinned. To cite it in a reply, write `cause` including the backticks."], new[] { shown, updated, pinned }.Select(ToolText));
		Assert.Equal(["p95", "p95", "cause"], blocks.Applied.Select(operation => operation.Id));
		Assert.Equal(7, Assert.IsType<AgentBlockOperation.Show>(blocks.Applied[0]).Block.Table!.Rows[0][0].Number);
		Assert.True(refused.RootElement.GetProperty("result").GetProperty("isError").GetBoolean());
		Assert.Equal("The conversation is restarting; nothing changed", ToolText(refused));
	}

	private sealed class AppliedBlocks : IStructuredAgentBlocks {
		public List<AgentBlockOperation> Applied { get; } = [];

		public bool Restarting { get; set; }

		public AgentBlock? Find(string id) => Applied.OfType<AgentBlockOperation.Show>().FirstOrDefault(show => show.Id == id)?.Block;

		public AgentPaneMessage? Dashboard(string id) => null;

		public bool Apply(AgentBlockOperation operation) {
			if (!Restarting) Applied.Add(operation);
			return !Restarting;
		}
	}

	private static Task<JsonDocument> CallBlockAsync(McpServer server, string token, string arguments) =>
		CallToolAsync(server, token, "showBlock", arguments);

	private static async Task<JsonDocument> CallToolAsync(McpServer server, string token, string name, string arguments) {
		using var response = await PostHttpAsync(server.Port, Request(2, "tools/call", $$"""{"name":"{{name}}","arguments":{{arguments}}}"""), token);
		return await TestMcp.ReadResponseAsync(response);
	}
}
