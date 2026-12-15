using System.Collections.Frozen;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Weavie.Core.Agents;

/// <summary>A chart, table, finding or walkthrough an agent shows in its pane and changes in place; it holds only its latest state.</summary>
public sealed record AgentBlock {
	/// <summary>The agent-chosen id, unique within its conversation.</summary>
	public required string Id { get; init; }

	/// <summary>The title shown above the block.</summary>
	public required string Title { get; init; }

	/// <summary>When an update last changed the block, as Unix milliseconds; null until the first update.</summary>
	public long? UpdatedAtMs { get; init; }

	/// <summary>The pin event that supplied this finding's evidence; absent on older blocks.</summary>
	public string? FindingRevision { get; init; }

	/// <summary>Whether the retained finding predates snapshots and its later canonical body was discarded.</summary>
	public bool? EvidenceUnavailable { get; init; }

	/// <summary>The chart, when the block is one.</summary>
	public AgentChart? Chart { get; init; }

	/// <summary>The table, when the block is one.</summary>
	public AgentTable? Table { get; init; }

	/// <summary>The finding, when the block is one.</summary>
	public AgentFinding? Finding { get; init; }

	/// <summary>The walkthrough, when the block is one.</summary>
	public AgentWalkthrough? Walkthrough { get; init; }

	/// <summary>The block's kind: <c>chart</c>, <c>table</c>, <c>finding</c> or <c>walkthrough</c>.</summary>
	[JsonIgnore]
	public string Kind => Chart is not null ? "chart" : Table is not null ? "table" : Finding is not null ? "finding" : "walkthrough";
}

/// <summary>One thing the agent learned, pinned in the conversation; the block's title states it.</summary>
public sealed record AgentFinding {
	/// <summary>The finding in plain spoken sentences.</summary>
	public string? Say { get; init; }

	/// <summary>The separate things to know about the finding, each a row the user opens.</summary>
	public IReadOnlyList<AgentFindingPoint>? Points { get; init; }

	/// <summary>The evidence behind the finding, as markdown; closed until the user opens it.</summary>
	public string? Detail { get; init; }

	/// <summary>The call path the finding rests on.</summary>
	public AgentCallPath? Path { get; init; }

	/// <summary>The chart the finding rests on.</summary>
	public AgentChart? Chart { get; init; }

	/// <summary>The table the finding rests on.</summary>
	public AgentTable? Table { get; init; }
}

/// <summary>One thing to know about a finding: a head the user scans and the text it opens to, with points of its own.</summary>
public sealed record AgentFindingPoint {
	/// <summary>The point in a few words.</summary>
	public required string Head { get; init; }

	/// <summary>The point in full.</summary>
	public required string Text { get; init; }

	/// <summary>The place the point is about: a path and line, a command or a doc.</summary>
	public string? Where { get; init; }

	/// <summary><c>unverified</c>, <c>gap</c> or <c>fix</c>.</summary>
	public string? Mark { get; init; }

	/// <summary>Points under this one.</summary>
	public IReadOnlyList<AgentFindingPoint>? Points { get; init; }
}

/// <summary>The code that runs, frame by frame, in the order it runs.</summary>
public sealed record AgentCallPath {
	/// <summary>What the path shows.</summary>
	public string? Title { get; init; }

	/// <summary>The places the code runs through.</summary>
	public required IReadOnlyList<AgentCallFrame> Frames { get; init; }
}

/// <summary>One place a call path runs through.</summary>
public sealed record AgentCallFrame {
	/// <summary>The file, relative to the worktree.</summary>
	public required string Path { get; init; }

	/// <summary>The 1-based line that runs.</summary>
	public required int Line { get; init; }

	/// <summary>Text on that line that names what runs there.</summary>
	public required string Token { get; init; }

	/// <summary>What happens at this frame.</summary>
	public required string Text { get; init; }

	/// <summary>A word or two marking the frame the finding turns on.</summary>
	public string? Flag { get; init; }

	/// <summary>The line <see cref="Code"/> starts at; Weavie sets it.</summary>
	public int? From { get; init; }

	/// <summary>The lines around the frame as the file held them when it was pinned; Weavie sets it.</summary>
	public string? Code { get; init; }

	/// <summary>The file's line count when it was pinned; Weavie sets it.</summary>
	public int? Lines { get; init; }
}

/// <summary>A chart description: Weavie owns the format and draws it.</summary>
public sealed record AgentChart {
	/// <summary><c>line</c>, <c>area</c>, <c>bar</c>, or <c>scatter</c>.</summary>
	public required string Kind { get; init; }

	/// <summary>The horizontal axis; its <see cref="AgentChartAxis.Type"/> is required.</summary>
	public required AgentChartAxis X { get; init; }

	/// <summary>The left vertical axis.</summary>
	public AgentChartAxis? Y { get; init; }

	/// <summary>The optional right vertical axis.</summary>
	public AgentChartAxis? Y2 { get; init; }

	/// <summary>The plotted series.</summary>
	public required IReadOnlyList<AgentChartSeries> Series { get; init; }

	/// <summary>Horizontal reference lines.</summary>
	public IReadOnlyList<AgentChartThreshold>? Thresholds { get; init; }

	/// <summary>Shaded ranges.</summary>
	public IReadOnlyList<AgentChartBand>? Bands { get; init; }
}

/// <summary>One chart axis.</summary>
public sealed record AgentChartAxis {
	/// <summary>The x axis's scale: <c>time</c>, <c>category</c>, or <c>number</c>; absent on a y axis.</summary>
	public string? Type { get; init; }

	/// <summary>The axis label.</summary>
	public string? Label { get; init; }

	/// <summary>The unit appended to values.</summary>
	public string? Unit { get; init; }
}

/// <summary>One named series.</summary>
public sealed record AgentChartSeries {
	/// <summary>The series name, unique within the chart.</summary>
	public required string Name { get; init; }

	/// <summary><c>solid</c> (default) or <c>comparison</c>, drawn dashed and dim.</summary>
	public string? Style { get; init; }

	/// <summary><c>y</c> (default) or <c>y2</c>.</summary>
	public string? Axis { get; init; }

	/// <summary>The <c>[x, y]</c> points; a time x is stored as Unix milliseconds.</summary>
	public required IReadOnlyList<IReadOnlyList<AgentBlockValue>> Points { get; init; }
}

/// <summary>A horizontal reference line.</summary>
public sealed record AgentChartThreshold {
	/// <summary>The line's label.</summary>
	public string? Label { get; init; }

	/// <summary><c>y</c> (default) or <c>y2</c>.</summary>
	public string? Axis { get; init; }

	/// <summary>The line's value.</summary>
	public required double Value { get; init; }
}

/// <summary>A shaded range along one axis.</summary>
public sealed record AgentChartBand {
	/// <summary>The band's label.</summary>
	public string? Label { get; init; }

	/// <summary><c>x</c> (default), <c>y</c>, or <c>y2</c>.</summary>
	public string? Axis { get; init; }

	/// <summary>Where the band starts.</summary>
	public required AgentBlockValue From { get; init; }

	/// <summary>Where the band ends.</summary>
	public required AgentBlockValue To { get; init; }
}

/// <summary>A table description.</summary>
public sealed record AgentTable {
	/// <summary>The number of full replacements of this table. Appends preserve it across row turnover.</summary>
	public long ReplacementCount { get; init; }

	/// <summary>The identity of the first row. Subsequent rows have consecutive identities within this block.</summary>
	public long FirstRowId { get; init; }

	/// <summary>The columns, in order.</summary>
	public required IReadOnlyList<AgentTableColumn> Columns { get; init; }

	/// <summary>The rows; each has one value per column.</summary>
	public required IReadOnlyList<IReadOnlyList<AgentBlockValue>> Rows { get; init; }
}

/// <summary>One table column.</summary>
public sealed record AgentTableColumn {
	/// <summary>The column header.</summary>
	public required string Name { get; init; }

	/// <summary><c>time</c>, <c>number</c>, <c>text</c>, or <c>level</c>.</summary>
	public required string Type { get; init; }
}

/// <summary>A JSON scalar in a block: a number, a string, or null.</summary>
[JsonConverter(typeof(AgentBlockValueConverter))]
public readonly record struct AgentBlockValue(double? Number, string? Text) {
	/// <summary>Whether the value is JSON null.</summary>
	public bool IsNull => Number is null && Text is null;

	/// <inheritdoc/>
	public override string ToString() =>
		Number is { } number ? number.ToString(CultureInfo.InvariantCulture) : Text ?? string.Empty;
}

/// <summary>Reads and writes an <see cref="AgentBlockValue"/> as a bare JSON scalar.</summary>
public sealed class AgentBlockValueConverter : JsonConverter<AgentBlockValue> {
	/// <inheritdoc/>
	public override bool HandleNull => true;

	/// <inheritdoc/>
	public override AgentBlockValue Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.TokenType switch {
		JsonTokenType.Number => reader.GetDouble() is var number && double.IsFinite(number)
			? new(number, null)
			: throw new JsonException("A block value must be a finite number."),
		JsonTokenType.String => new(null, reader.GetString()),
		JsonTokenType.Null => default,
		_ => throw new JsonException("A block value must be a number, a string, or null."),
	};

	/// <inheritdoc/>
	public override void Write(Utf8JsonWriter writer, AgentBlockValue value, JsonSerializerOptions options) {
		if (value.Number is { } number) writer.WriteNumberValue(number);
		else if (value.Text is { } text) writer.WriteStringValue(text);
		else writer.WriteNullValue();
	}
}

/// <summary>What an agent's block tool call asks for: a new block (show) or a change to one (update).</summary>
public sealed record AgentBlockRequest {
	/// <summary>The block id.</summary>
	public required string Id { get; init; }

	/// <summary>The title; required to show, optional to update.</summary>
	public string? Title { get; init; }

	/// <summary>A whole chart, to show or to replace the current one.</summary>
	public AgentChart? Chart { get; init; }

	/// <summary>A whole table, to show or to replace the current one.</summary>
	public AgentTable? Table { get; init; }

	/// <summary>Points or rows to add to the current block.</summary>
	public AgentBlockAppend? Append { get; init; }

	/// <summary>The dashboard a shown block joins; refused on an update.</summary>
	public AgentDashboardRequest? Dashboard { get; init; }
}

/// <summary>What an agent's <c>pinFinding</c> call asks for.</summary>
public sealed record AgentFindingRequest {
	/// <summary>The finding's id; pinning it again replaces the finding.</summary>
	public required string Id { get; init; }

	/// <summary>One sentence that states the finding.</summary>
	public required string Title { get; init; }

	/// <summary>The finding in plain spoken sentences.</summary>
	public string? Say { get; init; }

	/// <summary>The separate things to know about it.</summary>
	public IReadOnlyList<AgentFindingPoint?>? Points { get; init; }

	/// <summary>The evidence behind it, as markdown.</summary>
	public string? Detail { get; init; }

	/// <summary>One sentence on what a pin of an existing id changed.</summary>
	public string? Change { get; init; }

	/// <summary>A call path as evidence.</summary>
	public AgentCallPath? Path { get; init; }

	/// <summary>A chart as evidence.</summary>
	public AgentChart? Chart { get; init; }

	/// <summary>A table as evidence.</summary>
	public AgentTable? Table { get; init; }
}

/// <summary>A dashboard named by the block that joins it; the first block to name it sets its title.</summary>
public sealed record AgentDashboardRequest {
	/// <summary>The dashboard id, unique within its conversation.</summary>
	public required string Id { get; init; }

	/// <summary>The dashboard's title.</summary>
	public required string Title { get; init; }
}

/// <summary>Data appended to a block.</summary>
public sealed record AgentBlockAppend {
	/// <summary>Points to add, by existing series name.</summary>
	public IReadOnlyList<AgentChartSeriesPoints>? Series { get; init; }

	/// <summary>Rows to add to a table.</summary>
	public IReadOnlyList<IReadOnlyList<AgentBlockValue>>? Rows { get; init; }

	/// <summary>How many of the newest points per series, or rows, to keep; part of the append so a schema can require it.</summary>
	public required int Keep { get; init; }
}

/// <summary>Points appended to one existing series.</summary>
public sealed record AgentChartSeriesPoints {
	/// <summary>The existing series' name.</summary>
	public required string Name { get; init; }

	/// <summary>The <c>[x, y]</c> points to add.</summary>
	public required IReadOnlyList<IReadOnlyList<AgentBlockValue>> Points { get; init; }
}

/// <summary>A validated block tool call, applied when the call's transcript row is claimed.</summary>
/// <param name="Id">The block's id.</param>
/// <param name="Sources">The copies of code a walkthrough cites, saved beside its block by hash; empty for any other block.</param>
public abstract record AgentBlockOperation(string Id, IReadOnlyDictionary<string, string> Sources) {
	/// <summary>Shows a new block, in <paramref name="Dashboard"/> when it names one.</summary>
	public sealed record Show(AgentBlock Block, AgentDashboardRequest? Dashboard, IReadOnlyDictionary<string, string> Sources)
		: AgentBlockOperation(Block.Id, Sources);

	/// <summary>Changes an existing chart or table.</summary>
	public sealed record Update(AgentBlockRequest Request) : AgentBlockOperation(Request.Id, FrozenDictionary<string, string>.Empty);

	/// <summary>Pins a finding, replacing the one already pinned under its id; <paramref name="Change"/> says what changed, and only a pin checked against that finding has one.</summary>
	public sealed record Pin(AgentBlock Block, string? Change) : AgentBlockOperation(Block.Id, FrozenDictionary<string, string>.Empty);

	/// <summary>Changes an existing walkthrough, one change at a time, with the copies of code it newly cites.</summary>
	public sealed record Walkthrough(string WalkthroughId, IReadOnlyList<AgentWalkthroughChange> Changes, IReadOnlyDictionary<string, string> Sources)
		: AgentBlockOperation(WalkthroughId, Sources);
}

/// <summary>A block and the provider and Weavie conversation that own it.</summary>
public sealed record AgentBlockState(string ProviderId, string? ConversationId, AgentBlock Block);

/// <summary>A block's latest state at the output generation and revision that last changed it.</summary>
public sealed record AgentBlockRecord(long Generation, long Revision, AgentBlockState State);

/// <summary>Source-generated block contracts, shared by the tool server and the conversation store.</summary>
[JsonSourceGenerationOptions(
	PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
	UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
	NumberHandling = JsonNumberHandling.AllowReadingFromString,
	RespectNullableAnnotations = true,
	DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(AgentBlockRequest))]
[JsonSerializable(typeof(AgentWalkthroughRequest))]
[JsonSerializable(typeof(AgentFindingRequest))]
[JsonSerializable(typeof(AgentBlock))]
public sealed partial class AgentBlockJson : JsonSerializerContext;
