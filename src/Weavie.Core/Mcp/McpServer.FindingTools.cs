using System.Text.Json;
using System.Text.Json.Nodes;
using Weavie.Core.Agents;
using Weavie.Core.Configuration;
using static Weavie.Core.Mcp.McpSchema;

namespace Weavie.Core.Mcp;

// pinFinding: one thing the agent learned, shown where it was pinned. See docs/specs/findings.md.
public sealed partial class McpServer {
	private const string PinFindingTool = AgentBlockRules.PinTool;

	// The tool without and with 'say', which agent.findings.plainLanguage adds and requires.
	private static readonly string[] FindingToolEntries = [FindingTool(say: false), FindingTool(say: true)];

	private static string FindingTool(bool say) {
		var properties = new JsonObject {
			["id"] = Described(Text(), AgentBlockRules.IdRule + "."),
			["title"] = Described(Text(), "One sentence that states the finding: what the user takes away before opening any row. Always visible."),
		};
		if (say) {
			properties["say"] = Described(Text(), "The finding as you would say it aloud to the user in a few plain sentences: what it is and what it means for them. "
				+ "Weavie can play it to the user one word at a time, with nothing else on screen, so it holds only words a person takes in at a glance: "
				+ "no paths, code names, symbols or lists. The other parts carry those.");
		}
		properties["points"] = Described(Points(1), "The rest of what there is to know about this one finding, each a row the user opens: what it means, what to do about it, its exceptions, how you know it. "
			+ "A thing you learned that the title does not state is a finding of its own, not a point. "
			+ $"A point has a 'head' the user scans, the 'text' whose first line shows under it and which opening the row shows whole, and points under it, up to {AgentBlockLimits.FindingDepth} levels.");
		properties["detail"] = Described(Text(), "Markdown, for what reads better as running text or fits no other part.");
		properties["change"] = Described(Text(), "For an id that is already pinned, and required then: one sentence saying what this pin changes.");
		properties["path"] = Described(Object(new JsonObject {
			["title"] = Described(Text(), "What the path shows, e.g. 'How a save reaches the review'."),
			["frames"] = Described(Array(Object(new JsonObject {
				["path"] = Described(Text(), "The file, relative to the worktree."),
				["line"] = Described(Integer(), "The line that runs: the call that leads to the next frame, or the statement the finding is about."),
				["token"] = Described(Text(), "Text on that line that names what runs there, e.g. the method called; Weavie marks it. It must appear on the line exactly."),
				["text"] = Described(Text(), "One plain sentence: what happens at this frame."),
				["flag"] = Described(Text(), "A word or two on the frame the finding turns on, e.g. 'waits here'."),
			}, "path", "line", "token", "text")), $"The places the code runs through, in the order it runs; 2 to {AgentBlockLimits.Frames}."),
		}, "frames"), "A call path, for a finding about how control gets from one place to another. "
			+ "You send where each frame is, never code: Weavie reads the lines, checks every frame, refuses a wrong one with the real text, "
			+ "and shows the frames as a stack with the code at each one.");
		properties["chart"] = Described(Chart(), "Evidence that is numbers over time or across categories, drawn in the finding.");
		properties["table"] = Described(Table(), "Evidence that is rows of data, drawn in the finding.");
		return Tool(PinFindingTool,
			"Pin a finding in the conversation, where Weavie shows it the moment you pin it. "
				+ "A finding pinned when you learn it is read while you work and not at the end. "
				+ "A finding is one thing you now know. Its title states it in one sentence. "
				+ (say ? "'say' is the finding in plain spoken sentences, which the user can have played to them one word at a time. " : "")
				+ "Inside it are parts, all optional, and you send the ones this finding has: 'points' are the rest of what there is to know about this one finding, "
				+ "such as what it means, what to do about it, its exceptions and how you know it, each a short head the user scans and opens to its text, "
				+ "so the user reads as deep as they care to. A point shows as a few words under the title until the user opens it, "
				+ "so another thing you learned is its own finding, not a point. Of the other parts, 'path' is a call path: the code that runs, frame by frame, "
				+ "which the user steps through and opens at each line; 'chart' and 'table' are data; 'detail' is free text. Weavie draws them in that order. "
				+ "Pinning the same id again replaces that finding, which is how you correct one that turned out wrong or add what you learned since. "
				+ "The user sees your 'change' sentence where you pinned again, and the finding is marked as updated. "
				+ "A pinned finding sits above your reply in the conversation, so don't repeat its content in your reply.",
			say ? Object(properties, "id", "title", "say") : Object(properties, "id", "title")).ToJsonString();
	}

	// Each level is spelled out, since agents read a schema that refers to itself poorly.
	private static JsonObject Points(int level) {
		var point = new JsonObject {
			["head"] = Described(Text(), "Two to six words that state this point. They stay visible on the row even with previews off; under them the row previews the first line of the text."),
			["text"] = Described(Text(), "The point in full: its first line is previewed on the row, and opening the row shows all of it."),
			["where"] = Described(Text(), "When the point is about a place: path:line, a command, or a doc. Weavie links it."),
			["mark"] = Described(Enum(AgentBlockRules.FindingMarks), "unverified: you inferred it and did not see it. gap: something you did not check. fix: what to change."),
		};
		if (level < AgentBlockLimits.FindingDepth) {
			point["points"] = Described(Points(level + 1), "Points under this one, shown when the user opens it: what only someone who cares about this point needs, "
				+ "such as how you know it, the numbers behind it, or its exceptions.");
		}
		var list = Array(Object(point, "head", "text"));
		list["maxItems"] = AgentBlockLimits.FindingPoints;
		return list;
	}

	// The schema follows the setting when the caller lists its tools, and the caller's pins follow the schema it got.
	private string ListFindingTool(RegistryGrant grant) {
		grant.ListedSay = _settingsTools?.Store.RequireBool(AgentSettings.PlainLanguageFindings) ?? false;
		return FindingToolEntries[grant.ListedSay ? 1 : 0];
	}

	private StagedBlock StagePinFinding(JsonElement args, InflightCall call) =>
		StageBlock(args, call, PinFindingTool, AgentBlockJson.Default.AgentFindingRequest, request => {
			var current = call.Blocks.Find(request.Id);
			return (AgentBlockRules.Pin(request, current, _walkthroughs.Begin(), call.ListedSay),
				$"Finding '{request.Id}' is {(current is null ? "pinned" : "replaced, and the user is shown what changed")}. The user has it in front of them now, so don't restate what it says in your reply.");
		});
}
