using Weavie.Core.Agents;
using Weavie.Core.FileSystem;
using Weavie.Core.Mcp;
using Xunit;

namespace Weavie.Core.Tests;

public sealed class AgentBlockTests {
	private static readonly AgentChart Line = new() {
		Kind = "line",
		X = new() { Type = "time" },
		Series = [new() { Name = "now", Points = [[new(null, "2026-11-12T14:00:00Z"), new(null, "318")]] }],
	};

	[Fact]
	public void ShowNormalizesTimesAndNumbers() {
		var show = Assert.IsType<AgentBlockOperation.Show>(AgentBlockRules.Validate(new() { Id = "p95", Title = " p95 ", Chart = Line }, null, show: true));

		Assert.Equal("p95", show.Block.Title);
		Assert.Equal(DateTimeOffset.Parse("2026-11-12T14:00:00Z", System.Globalization.CultureInfo.InvariantCulture).ToUnixTimeMilliseconds(), show.Block.Chart!.Series[0].Points[0][0].Number);
		Assert.Equal(318, show.Block.Chart.Series[0].Points[0][1].Number);
		Assert.Null(show.Block.UpdatedAtMs);
	}

	[Theory]
	[InlineData("""{"id":"p95","title":"t","chart":{"kind":"line","x":{"type":"number"},"series":[{"name":"s","points":[[1,"x"]]}]}}""", "chart.series[0].points[0][1] is 'x'; it must be a number.")]
	[InlineData("""{"id":"p95","title":"t","chart":{"kind":"line","x":{"type":"number"},"series":[{"name":"s","axis":"y2","points":[]}]}}""", "chart.series[0] uses axis y2, but the chart has no y2.")]
	[InlineData("""{"id":"p 95","title":"t","table":{"columns":[{"name":"a","type":"text"}],"rows":[]}}""", "id must be 1-64 letters, digits, '.', '_' or '-'.")]
	[InlineData("""{"id":"p95","title":"t","table":{"columns":[{"name":"a","type":"text"}],"rows":[["a","b"]]}}""", "table.rows[0] has 2 values; the table has 1 columns.")]
	[InlineData("""{"id":"p95","title":"t","chart":{"kind":"line","x":{"type":"time"},"series":[{"name":"s","points":[null]}]}}""", "chart.series[0].points[0] must not be null.")]
	[InlineData("""{"id":"p","title":"t","chart":{"kind":"line","x":{"type":"number"},"series":[{"name":"s","points":[]}],"thresholds":[{"value":1e999}]}}""", "chart.thresholds[0].value must be a finite number.")]
	public void RefusalsNameTheField(string json, string message) {
		var request = System.Text.Json.JsonSerializer.Deserialize(json, AgentBlockJson.Default.AgentBlockRequest)!;
		Assert.Equal(message, Assert.Throws<AgentBlockException>(() => AgentBlockRules.Validate(request, null, show: true)).Message);
	}

	[Theory]
	[InlineData("""{"id":null,"title":"t"}""")]
	[InlineData("""{"id":"p","title":"t","chart":{"kind":"line","x":null,"series":[]}}""")]
	[InlineData("""{"id":"p","title":"t","chart":{"kind":"line","x":{"type":"number"},"series":[{"name":"s","points":[[1e999,1]]}]}}""")]
	[InlineData("""{"id":"p","append":{"rows":[["a"]]}}""")]
	public void MalformedRequestsFailAsJson(string json) =>
		Assert.ThrowsAny<System.Text.Json.JsonException>(() => System.Text.Json.JsonSerializer.Deserialize(json, AgentBlockJson.Default.AgentBlockRequest));

	[Fact]
	public void ADashboardIsNamedOnShowOnly() {
		var show = Assert.IsType<AgentBlockOperation.Show>(AgentBlockRules.Validate(
			new() { Id = "p95", Title = "t", Chart = Line, Dashboard = new() { Id = "rollout", Title = " Checkout rollout " } }, null, show: true));
		Assert.Equal(new AgentDashboardRequest { Id = "rollout", Title = "Checkout rollout" }, show.Dashboard);

		Assert.Equal("dashboard.id must be 1-64 letters, digits, '.', '_' or '-'.", Assert.Throws<AgentBlockException>(() => AgentBlockRules.Validate(
			new() { Id = "p95", Title = "t", Chart = Line, Dashboard = new() { Id = "roll out", Title = "t" } }, null, show: true)).Message);
		Assert.Equal("dashboard.title is required.", Assert.Throws<AgentBlockException>(() => AgentBlockRules.Validate(
			new() { Id = "p95", Title = "t", Chart = Line, Dashboard = new() { Id = "rollout", Title = " " } }, null, show: true)).Message);
		Assert.StartsWith("updateBlock cannot move a block into a dashboard", Assert.Throws<AgentBlockException>(() => AgentBlockRules.Validate(
			new() { Id = "p95", Chart = Line, Dashboard = new() { Id = "rollout", Title = "t" } }, show.Block, show: false)).Message);
	}

	[Fact]
	public void TheFirstBlockCreatesTheDashboardRow_AndALaterTurnsBlockCarriesItsLine() {
		var dashboard = new AgentDashboardRequest { Id = "rollout", Title = "Checkout rollout" };
		var row = new AgentPaneMessage { Type = "item-completed", ProviderId = "p", ThreadId = "t", TurnId = "7", ItemId = "tool:1", ItemType = "block", BlockId = "p95" };

		var created = AgentDashboards.Rows(null, dashboard, row);
		Assert.Equal(2, created.Count);
		Assert.True(AgentDashboards.IsMarker(created[0], "rollout"));
		Assert.Equal(("t", "7", "Checkout rollout"), (created[0].ThreadId, created[0].TurnId, created[0].Summary));
		Assert.Equal(("dashboard:rollout", (string?)null), (created[1].ParentItemId, created[1].Text));

		var sameTurn = Assert.Single(AgentDashboards.Rows(created[0], dashboard with { Title = "ignored" }, row with { ItemId = "tool:2" }));
		Assert.Null(sameTurn.Text);
		var later = Assert.Single(AgentDashboards.Rows(created[0], dashboard, row with { ItemId = "tool:3", TurnId = "12" }));
		Assert.Equal(("dashboard:rollout", "added to Checkout rollout"), (later.ParentItemId, later.Text));
		Assert.Equal("dashboard:rollout@", AgentDashboards.TabPath(null, "rollout"));
		Assert.Equal("dashboard:rollout@side", AgentDashboards.TabPath("side", "rollout"));
	}

	[Fact]
	public void TooManyPointsIsRefusedWithTheLimit() {
		var points = Enumerable.Range(0, AgentBlockLimits.Points + 1).Select(index => (IReadOnlyList<AgentBlockValue>)[new(index, null), new(index, null)]).ToList();
		var chart = Line with { X = new() { Type = "number" }, Series = [new() { Name = "s", Points = points }] };

		var error = Assert.Throws<AgentBlockException>(() => AgentBlockRules.Validate(new() { Id = "p", Title = "t", Chart = chart }, null, show: true));
		Assert.Equal("chart.series[0].points has 5,001 points; the limit is 5,000 per series. Aggregate and resend.", error.Message);
	}

	[Fact]
	public void UpdatesApplyToTheCurrentBlockOnly() {
		var shown = ((AgentBlockOperation.Show)AgentBlockRules.Validate(new() { Id = "p95", Title = "t", Chart = Line }, null, show: true)).Block;
		Assert.Throws<AgentBlockException>(() => AgentBlockRules.Validate(new() { Id = "p95", Title = "t", Chart = Line }, shown, show: true));
		Assert.Throws<AgentBlockException>(() => AgentBlockRules.Validate(new() { Id = "p95", Chart = Line }, null, show: false));
		var added = AgentBlockRules.Apply(shown, AgentBlockRules.Validate(new() {
			Id = "p95",
			Append = new() { Keep = 2, Series = [new() { Name = "other", Points = [[new(9, null), new(9, null)]] }] },
		}, shown, show: false), 1)!;
		Assert.Equal(["now", "other"], added.Chart!.Series.Select(series => series.Name));

		var append = AgentBlockRules.Validate(new() {
			Id = "p95",
			Append = new() { Keep = 2, Series = [new() { Name = "now", Points = [[new(2, null), new(2, null)], [new(3, null), new(3, null)]] }] },
		}, shown, show: false);
		var updated = AgentBlockRules.Apply(shown, append, 42)!;

		Assert.Equal([2.0, 3.0], updated.Chart!.Series[0].Points.Select(point => point[1].Number!.Value));
		Assert.Equal(42, updated.UpdatedAtMs);
		Assert.Null(AgentBlockRules.Apply(null, append, 42));
		Assert.Null(AgentBlockRules.Apply(updated, new AgentBlockOperation.Show(shown, null, new Dictionary<string, string>()), 42));
	}

	[Fact]
	public void RetainedTableRowsKeepTheirIdsAcrossAppendsAndReplacementsStartANewRange() {
		var table = new AgentTable { Columns = [new() { Name = "n", Type = "number" }], Rows = [[new(1, null)], [new(1, null)], [new(1, null)]] };
		var shown = new AgentBlock { Id = "t", Title = "t", Table = table };
		static AgentBlock Update(AgentBlock block, AgentBlockRequest request) =>
			AgentBlockRules.Apply(block, AgentBlockRules.Validate(request, block, show: false), 1)!;
		var append = new AgentBlockRequest { Id = "t", Append = new() { Keep = 3, Rows = [[new(1, null)]] } };
		var updated = Update(Update(shown, append), append);
		Assert.Equal(2, updated.Table!.FirstRowId);
		var replaced = Update(updated, new() { Id = "t", Table = table });
		Assert.Equal(5, replaced.Table!.FirstRowId);

		var turnover = Update(updated, append).Table!;
		var replacement = Update(shown, new() { Id = "t", Table = table });
		Assert.Equal(replacement.Table!.FirstRowId, turnover.FirstRowId);
		Assert.Equal(0, turnover.ReplacementCount);
		Assert.Equal(1, replacement.Table.ReplacementCount);
		Assert.Equal(1, Update(replacement, append).Table!.ReplacementCount);
		Assert.Equal(2, Update(replacement, new() { Id = "t", Table = table }).Table!.ReplacementCount);
	}

	[Fact]
	public void AnAppendValidatedAgainstAnOlderTableNoLongerApplies() {
		var columns = new AgentTable { Columns = [new() { Name = "a", Type = "text" }], Rows = [] };
		var shown = new AgentBlock { Id = "t", Title = "t", Table = columns };
		var append = AgentBlockRules.Validate(new() { Id = "t", Append = new() { Keep = 5, Rows = [[new(null, "x")]] } }, shown, show: false);
		var widened = shown with { Table = columns with { Columns = [.. columns.Columns, new() { Name = "b", Type = "text" }] } };

		Assert.Null(AgentBlockRules.Apply(widened, append, 1));
		Assert.Single(AgentBlockRules.Apply(shown, append, 1)!.Table!.Rows);
	}

	private static WalkthroughReads NoFiles() => WalkthroughCapture.None.Begin();

	[Fact]
	public void AFindingsEvidenceIsChecked_AndEachFrameKeepsTheLinesAroundIt() {
		var files = new InMemoryFileSystem();
		files.WriteAllText("/repo/src/A.cs", string.Join('\n', Enumerable.Range(1, 12).Select(n => n == 6 ? "\tStart();" : n == 9 ? "\tRestore();" : $"\t// {n}")));
		WalkthroughReads Reads() => new WalkthroughCapture(files, "/repo", _ => false).Begin();
		static AgentCallFrame Frame(string path, int line, string token) => new() { Path = path, Line = line, Token = token, Text = " It runs. ", Flag = " " };
		string Refused(params AgentCallFrame[] frames) => Assert.Throws<AgentBlockException>(
			() => AgentBlockRules.Pin(new() { Id = "a", Title = "T", Path = new() { Frames = frames } }, null, Reads(), false)).Message;
		var table = new AgentTable { Columns = [new() { Name = "ms", Type = "number" }], Rows = [[new(null, "12")]] };

		var pin = Assert.IsType<AgentBlockOperation.Pin>(AgentBlockRules.Pin(new() {
			Id = "a",
			Title = "T",
			Path = new() { Title = " Startup ", Frames = [Frame("/repo/src/A.cs", 6, " Start"), Frame("src/A.cs", 9, "Restore") with { Flag = "waits here", Code = "from the agent" }] },
			Chart = Line,
			Table = table,
		}, null, Reads(), false));

		var finding = pin.Block.Finding!;
		Assert.Equal(("Startup", 318, 12), (finding.Path!.Title, finding.Chart!.Series[0].Points[0][1].Number, finding.Table!.Rows[0][0].Number));
		Assert.Equal(new AgentCallFrame { Path = "src/A.cs", Line = 6, Token = "Start", Text = "It runs.", From = 2, Lines = 12, Code = "\t// 2\n\t// 3\n\t// 4\n\t// 5\n\tStart();\n\t// 7\n\t// 8\n\tRestore();\n\t// 10" }, finding.Path.Frames[0]);
		Assert.Equal(("waits here", 5, "\t// 5\n\tStart();\n\t// 7\n\t// 8\n\tRestore();\n\t// 10\n\t// 11\n\t// 12"), (finding.Path.Frames[1].Flag, finding.Path.Frames[1].From, finding.Path.Frames[1].Code));
		Assert.Equal("path.frames[1]: line 8 of 'src/A.cs' does not contain 'Restore'. Line 8 is \"// 8\". 'Restore' is on line 9.",
			Refused(Frame("src/A.cs", 6, "Start"), Frame("src/A.cs", 8, "Restore")));
		Assert.Equal("path.frames[0]: Line 13 is outside 'src/A.cs', which has 12 line(s).", Refused(Frame("src/A.cs", 13, "Start"), Frame("src/A.cs", 9, "Restore")));
		Assert.Equal("path.frames[0].path: 'src/B.cs' doesn't exist.", Refused(Frame("src/B.cs", 1, "Start"), Frame("src/A.cs", 9, "Restore")));
		Assert.Equal("path.frames needs at least two frames; one place is a link in 'detail'.", Refused(Frame("src/A.cs", 6, "Start")));
		files.WriteAllText("/repo/min.js", new string('x', 9000));
		Assert.Equal("path.frames[0]: the lines around line 1 of 'min.js' hold 9,000 characters; a frame shows at most 8,000.",
			Refused(Frame("min.js", 1, "missing"), Frame("src/A.cs", 9, "Restore")));
	}

	[Fact]
	public void AFindingIsReplacedByItsNextPin_AndNeverSharesAnIdWithAChart() {
		var chart = new AgentBlock { Id = "a", Title = "Chart", Chart = Line };
		var first = AgentBlockRules.Pin(new() { Id = "a", Title = "First", Detail = "why", Change = "Nothing yet." }, null, NoFiles(), false);
		var finding = AgentBlockRules.Apply(null, first, 1)!;
		var second = AgentBlockRules.Pin(new() { Id = "a", Title = "Second", Detail = " ", Change = " Now second. " }, finding, NoFiles(), false);

		Assert.Equal(("finding", "why", null), (finding.Kind, finding.Finding!.Detail, finding.UpdatedAtMs));
		Assert.Equal(("Second", null, 2), AgentBlockRules.Apply(finding, second, 2) is { } replaced ? (replaced.Title, replaced.Finding!.Detail, replaced.UpdatedAtMs) : default);
		Assert.Equal((null, "Now second."), (((AgentBlockOperation.Pin)first).Change, ((AgentBlockOperation.Pin)second).Change));
		Assert.StartsWith("Finding 'a' is already pinned, so this pin replaces it. Say what changed in one sentence in 'change'",
			Assert.Throws<AgentBlockException>(() => AgentBlockRules.Pin(new() { Id = "a", Title = "Third", Change = " " }, finding, NoFiles(), false)).Message, StringComparison.Ordinal);
		Assert.Null(AgentBlockRules.Apply(finding, first, 3));
		Assert.Null(AgentBlockRules.Apply(chart, first, 3));
		Assert.Equal("'a' is a chart you showed; pin the finding under another id.",
			Assert.Throws<AgentBlockException>(() => AgentBlockRules.Pin(new() { Id = "a", Title = "x" }, chart, NoFiles(), false)).Message);
		Assert.Equal("pinFinding requires a 'title'.",
			Assert.Throws<AgentBlockException>(() => AgentBlockRules.Pin(new() { Id = "a", Title = " " }, null, NoFiles(), false)).Message);
		Assert.Equal("Block 'a' is a finding; change it with pinFinding.",
			Assert.Throws<AgentBlockException>(() => AgentBlockRules.Validate(new() { Id = "a", Title = "x" }, finding, show: false)).Message);
		Assert.Equal("Block 'a' is already shown; change it with pinFinding.",
			Assert.Throws<AgentBlockException>(() => AgentBlockRules.Validate(new() { Id = "a", Title = "x" }, finding, show: true)).Message);
	}

	[Fact]
	public void AFindingKeepsItsPointsAndPlainText_WithinTheirLimits() {
		AgentFindingPoint Point(string head, string? mark = null, IReadOnlyList<AgentFindingPoint>? points = null) =>
			new() { Head = head, Text = $" {head} in full. ", Mark = mark, Points = points };
		AgentFinding Pinned(AgentFindingRequest request) =>
			((AgentBlockOperation.Pin)AgentBlockRules.Pin(request, null, NoFiles(), false)).Block.Finding!;
		string Refused(IReadOnlyList<AgentFindingPoint?> points) =>
			Assert.Throws<AgentBlockException>(() => AgentBlockRules.Pin(new() { Id = "a", Title = "T", Points = points }, null, NoFiles(), false)).Message;

		var finding = Pinned(new() {
			Id = "a",
			Title = "T",
			Say = " Plain words. ",
			Points = [Point("Where", "fix", [Point("Deeper", points: [Point("Deepest")])]) with { Where = " src/A.cs:3 " }],
		});
		var empty = Pinned(new() { Id = "a", Title = "T", Say = " ", Points = [] });

		Assert.Equal("Plain words.", finding.Say);
		var point = Assert.Single(finding.Points!);
		Assert.Equal(("Where", "Where in full.", "src/A.cs:3", "fix"), (point.Head, point.Text, point.Where, point.Mark));
		Assert.Equal("Deepest", point.Points![0].Points![0].Head);
		Assert.Equal((null, null), (empty.Say, empty.Points));
		Assert.Equal("points[0].points[0].points[0].points is a level 4 list; points nest at most 3 levels.",
			Refused([Point("1", points: [Point("2", points: [Point("3", points: [Point("4")])])])]));
		Assert.Equal("points has 21 items; the limit is 20.", Refused([.. Enumerable.Range(0, 21).Select(index => Point($"{index}"))]));
		Assert.Equal("points[0].mark must be unverified, gap, fix.", Refused([Point("Odd", "maybe")]));
		Assert.Equal("points[0].head is required.", Refused([Point(" ")]));
		Assert.Equal("points[0].text is required.", Refused([Point("Head") with { Text = " " }]));
		Assert.Equal("points[1] must not be null.", Refused([Point("Head"), null]));
	}

	[Fact]
	public void AFindingSavedWithOnlyItsDetail_StillReads_AndPointsRoundTrip() {
		var saved = System.Text.Json.JsonSerializer.Deserialize(
			"""{"id":"a","title":"T","finding":{"detail":"why"}}""", AgentBlockJson.Default.AgentBlock)!;
		var block = new AgentBlock { Id = "b", Title = "T", Finding = new() { Points = [new() { Head = "H", Text = "Body", Points = [new() { Head = "I", Text = "In" }] }] } };
		var read = System.Text.Json.JsonSerializer.Deserialize(
			System.Text.Json.JsonSerializer.Serialize(block, AgentBlockJson.Default.AgentBlock), AgentBlockJson.Default.AgentBlock)!;

		Assert.Equal(("why", null, null), (saved.Finding!.Detail, saved.Finding.Say, saved.Finding.Points));
		Assert.Equal("In", read.Finding!.Points![0].Points![0].Text);
	}

	[Theory]
	[InlineData("mcp__weavie__pinFinding", true)]
	[InlineData("mcp__weavie__updateBlock", true)]
	[InlineData("mcp.weavie.updateBlock", true)]
	[InlineData("updateBlock", true)]
	[InlineData("rg updateBlock src", false)]
	[InlineData("grep -r updateBlock", false)]
	[InlineData("mcp__weavie__showBlock", false)]
	[InlineData(null, false)]
	public void OnlyAToolTitleNamesAnUndrawnTool(string? title, bool names) =>
		Assert.Equal(names, AgentBlockRules.NamesUndrawnTool(title));

	[Theory]
	[InlineData("", true, false)]
	[InlineData("\n[[weavie", true, false)]
	[InlineData(" [[weavie:no-reply]]\n", true, true)]
	[InlineData("[[weavie:no-reply]] x", false, false)]
	[InlineData("Updated.", false, false)]
	public void TheNoReplyMessageIsMatchedWholeAndByPrefix(string text, bool couldBecome, bool isNoReply) =>
		Assert.Equal((couldBecome, isNoReply), (AgentNoReply.CouldBecome(text), AgentNoReply.Is(text)));

	[Fact]
	public void ClaimsAreSingleUseAndFoundInAnyRelayShape() {
		var claims = new AgentBlockClaims();
		var operation = new AgentBlockOperation.Show(new() { Id = "a", Title = "a" }, null, new Dictionary<string, string>());
		string token = claims.Stage(operation);

		Assert.Null(claims.Take("weavie-block:" + new string('0', 32), null));
		Assert.Same(operation, claims.Take("{\"result\":{\"content\":[{\"text\":\"" + token + " shown\"}]}}", null));
		Assert.Null(claims.Take(token, null));
		string fenced = claims.Stage(operation);
		Assert.Same(operation, claims.Take(null, [new AgentPaneContent { Type = "text", Text = "```\n" + fenced + "\n```" }]));
		claims.Stage(operation);
		Assert.Single(claims.Drain());
		Assert.Empty(claims.Drain());
		Assert.Throws<ToolUnavailableException>(() => claims.Find("a"));
		Assert.Throws<ToolUnavailableException>(() => claims.Dashboard("d"));
		claims.Bind(_ => null, _ => null);
		Assert.Throws<InvalidOperationException>(() => claims.Bind(_ => null, _ => null));
	}

	[Fact]
	public void OutputDropsABlockWithItsRow_AndSendsOnlyNewerBlocksInHistory() {
		var output = new ConversationOutput(new NullSink());
		var row = new AgentPaneMessage { Type = "item-completed", ProviderId = "p", TurnId = "1", ItemId = "tool:1", ItemType = "block", BlockId = "a" };
		var state = new AgentBlockState("p", null, new() { Id = "a", Title = "a" });
		output.Restore([row], [state]);
		Assert.NotNull(output.Block("p", null, "a"));
		var baseline = output.ReadHistory(null, null);
		Assert.Single(baseline.Blocks);

		output.WriteBlock(state, [row with { Type = "item-completed" }], () => { });
		Assert.Single(output.ReadHistory(baseline.Generation, baseline.Revision).Blocks);
		output.Write(new() { Type = "item-retracted", ProviderId = "p", TurnId = "1", ItemId = "tool:1" }, () => { });
		Assert.Null(output.Block("p", null, "a"));
	}

	[Fact]
	public void StagedShowsNameTheDashboardTheyWillCreate() {
		var claims = new AgentBlockClaims();
		claims.Stage(new AgentBlockOperation.Show(new() { Id = "a", Title = "a" }, new() { Id = "rollout", Title = "Checkout rollout" }, new Dictionary<string, string>()));
		Assert.Equal("Checkout rollout", claims.StagedTitle("rollout"));
		Assert.Null(claims.StagedTitle("other"));
	}

	[Fact]
	public void TheOutputFindsALiveDashboardRowOnly() {
		var output = new ConversationOutput(new NullSink());
		var marker = new AgentPaneMessage { Type = "item-completed", ProviderId = "p", TurnId = "1", ItemId = "dashboard:d", ItemType = AgentDashboards.ItemType, Summary = "D" };
		var member = new AgentPaneMessage { Type = "item-completed", ProviderId = "p", TurnId = "1", ItemId = "tool:1", ItemType = "block", BlockId = "a", ParentItemId = "dashboard:d" };
		output.WriteBlock(new("p", null, new() { Id = "a", Title = "a" }), [marker, member], () => { });

		Assert.Equal("D", output.View("p", null).Dashboard("d")?.Summary);
		Assert.Null(output.View("p", "side").Dashboard("d"));
		output.Write(new() { Type = AgentDashboards.Collapsed, ProviderId = "p", TurnId = "1", ItemId = "dashboard:d", Status = "collapsed" }, () => { });
		Assert.Equal("D", output.View("p", null).Dashboard("d")?.Summary);
		output.Write(new() { Type = "item-retracted", ProviderId = "p", TurnId = "1", ItemId = "dashboard:d" }, () => { });
		Assert.Null(output.View("p", null).Dashboard("d"));
	}

	private sealed class NullSink : IConversationOutputSink {
		public void Prefill(string text) { }
		public void Live(AgentPaneRecord record) { }
		public void Reset() { }
		public void Block(AgentBlockRecord record) { }
	}
}
