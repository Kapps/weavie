namespace Weavie.Core.Agents;

// Findings: a block whose title states one thing the agent learned. See docs/specs/findings.md.
public static partial class AgentBlockRules {
	/// <summary>The MCP tool that pins a finding.</summary>
	public const string PinTool = "pinFinding";

	/// <summary>The marks a finding's point can carry.</summary>
	public static readonly IReadOnlyList<string> FindingMarks = ["unverified", "gap", "fix"];

	/// <summary>
	/// Validates a pin against the conversation's current block with that id, and its call path against the files it
	/// cites through <paramref name="reads"/>; a finding has no length limit. <paramref name="sayRequired"/> refuses a
	/// pin without its plain spoken sentences.
	/// </summary>
	public static AgentBlockOperation Pin(AgentFindingRequest request, AgentBlock? current, WalkthroughReads reads, bool sayRequired) {
		ArgumentNullException.ThrowIfNull(request);
		ArgumentNullException.ThrowIfNull(reads);
		Id(request.Id, "id");
		if (current is { Finding: null }) Refuse($"'{request.Id}' is a {current.Kind} you showed; pin the finding under another id.");
		string title = request.Title.Trim();
		if (title.Length == 0) Refuse($"{PinTool} requires a 'title'.");
		if (sayRequired && string.IsNullOrWhiteSpace(request.Say)) Refuse($"{PinTool} requires 'say': the finding in a few plain spoken sentences.");
		string? change = current is not null && Text(request.Change, "change") is { Length: > 0 } given ? given : null;
		if (current is not null && change is null) {
			Refuse($"Finding '{request.Id}' is already pinned, so this pin replaces it. Say what changed in one sentence in 'change'; the user reads it where you pinned again.");
		}
		return new AgentBlockOperation.Pin(new AgentBlock {
			Id = request.Id,
			Title = title,
			Finding = new AgentFinding {
				Say = string.IsNullOrWhiteSpace(request.Say) ? null : request.Say.Trim(),
				Points = request.Points is { } points ? Points(points, "points", 1) : null,
				Detail = string.IsNullOrWhiteSpace(request.Detail) ? null : request.Detail,
				Path = request.Path is { } path ? CallPath(path, reads) : null,
				Chart = request.Chart is { } chart ? Chart(chart) : null,
				Table = request.Table is { } table ? Table(table) : null,
			},
		}, change);
	}

	// A point's head and place are short like any block text; its text, like the detail, has no limit.
	private static IReadOnlyList<AgentFindingPoint>? Points(IReadOnlyList<AgentFindingPoint?> points, string path, int depth) {
		if (depth > AgentBlockLimits.FindingDepth) Refuse($"{path} is a level {depth} list; points nest at most {AgentBlockLimits.FindingDepth} levels.");
		var items = Items(points, AgentBlockLimits.FindingPoints, path);
		return items.Count == 0 ? null : [.. items.Select((point, index) => {
			string at = $"{path}[{index}]";
			return new AgentFindingPoint {
				Head = Name(point.Head, at + ".head"),
				Text = string.IsNullOrWhiteSpace(point.Text) ? Fail<string>($"{at}.text is required.") : point.Text.Trim(),
				Where = Text(point.Where, at + ".where") is { Length: > 0 } where ? where : null,
				Mark = point.Mark is null ? null : OneOf(point.Mark, FindingMarks, at + ".mark"),
				Points = point.Points is { } sub ? Points(sub, at + ".points", depth + 1) : null,
			};
		})];
	}

	// Each frame is checked against its line, and keeps the lines around it as the file holds them now.
	private static AgentCallPath CallPath(AgentCallPath path, WalkthroughReads reads) {
		var frames = Items(path.Frames, AgentBlockLimits.Frames, "path.frames");
		if (frames.Count < 2) Refuse("path.frames needs at least two frames; one place is a link in 'detail'.");
		return new AgentCallPath {
			Title = Text(path.Title, "path.title") is { Length: > 0 } title ? title : null,
			Frames = [.. frames.Select((frame, index) => {
				string at = $"path.frames[{index}]";
				var file = reads.Cite(frame.Path, at + ".path");
				int line = frame.Line;
				if (file.LinesProblem(line, line) is { } outside) Refuse($"{at}: {outside}");
				string token = Name(frame.Token, at + ".token");
				int Above(int reach) => Math.Max(1, line - reach);
				int Below(int reach) => Math.Min(file.Lines.Length, line + reach);
				int from = Above(AgentBlockLimits.FrameContext);
				string code = file.Span(from, Below(AgentBlockLimits.FrameContext));
				if (code.Length > AgentBlockLimits.FrameCode) {
					Refuse($"{at}: the lines around line {line} of '{file.Path}' hold {code.Length:N0} characters; a frame shows at most {AgentBlockLimits.FrameCode:N0}.");
				}
				// After the size check, since the refusal quotes the line.
				if (file.TokenProblem(line, token, Above(AgentBlockLimits.FrameSearch), Below(AgentBlockLimits.FrameSearch)) is { } wrong) Refuse($"{at}: {wrong}");
				return frame with {
					Path = file.Path,
					Token = token,
					Text = Name(frame.Text, at + ".text"),
					Flag = Text(frame.Flag, at + ".flag") is { Length: > 0 } flag ? flag : null,
					From = from,
					Code = code,
					Lines = file.Lines.Length,
				};
			})],
		};
	}

	// Only a pin checked against the finding carries a change, so one checked as the first of its id never replaces it.
	private static AgentBlock? Repin(AgentBlock? current, AgentBlockOperation.Pin pin, long nowMs) =>
		current is null ? pin.Block : current.Finding is null || pin.Change is null ? null : pin.Block with { UpdatedAtMs = nowMs };
}
