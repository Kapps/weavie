namespace Weavie.Core.Agents;

// Findings: a block whose title states one thing the agent learned. See docs/specs/findings.md.
public static partial class AgentBlockRules {
	/// <summary>The MCP tool that pins a finding.</summary>
	public const string PinTool = "pinFinding";

	/// <summary>Validates a pin against the conversation's current block with that id; a finding has no length limit.</summary>
	public static AgentBlockOperation Pin(AgentFindingRequest request, AgentBlock? current) {
		ArgumentNullException.ThrowIfNull(request);
		if (!BlockId().IsMatch(request.Id)) Refuse($"id must be {IdRule}.");
		if (current is { Finding: null }) Refuse($"'{request.Id}' is a {current.Kind} you showed; pin the finding under another id.");
		string title = request.Title.Trim();
		if (title.Length == 0) Refuse($"{PinTool} requires a 'title'.");
		return new AgentBlockOperation.Pin(new AgentBlock {
			Id = request.Id,
			Title = title,
			Finding = new AgentFinding {
				Detail = string.IsNullOrWhiteSpace(request.Detail) ? null : request.Detail,
				Path = request.Path is { } path ? CallPath(path) : null,
				Chart = request.Chart is { } chart ? Chart(chart) : null,
				Table = request.Table is { } table ? Table(table) : null,
			},
		});
	}

	private static AgentCallPath CallPath(AgentCallPath path) {
		var frames = Items(path.Frames, AgentBlockLimits.Frames, "path.frames");
		if (frames.Count < 2) Refuse("path.frames needs at least two frames; one place is a link in 'detail'.");
		return new AgentCallPath {
			Title = Text(path.Title, "path.title") is { Length: > 0 } title ? title : null,
			Frames = [.. frames.Select((frame, index) => {
				string at = $"path.frames[{index}]";
				if (frame.Line < 1) Refuse($"{at}.line is {frame.Line}; lines start at 1.");
				return frame with {
					Path = Name(frame.Path, at + ".path"),
					Token = Name(frame.Token, at + ".token"),
					Text = Name(frame.Text, at + ".text"),
					Flag = Text(frame.Flag, at + ".flag") is { Length: > 0 } flag ? flag : null,
				};
			})],
		};
	}

	private static AgentBlock? Repin(AgentBlock? current, AgentBlock pinned, long nowMs) =>
		current is null ? pinned : current.Finding is null ? null : pinned with { UpdatedAtMs = nowMs };
}
