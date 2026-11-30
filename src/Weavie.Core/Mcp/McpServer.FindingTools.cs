using System.Text.Json;
using System.Text.Json.Nodes;
using Weavie.Core.Agents;
using static Weavie.Core.Mcp.McpSchema;

namespace Weavie.Core.Mcp;

// pinFinding: one thing the agent learned, shown where it was pinned. See docs/specs/findings.md.
public sealed partial class McpServer {
	private const string PinFindingTool = AgentBlockRules.PinTool;

	private static readonly string FindingToolEntry = Tool(PinFindingTool,
		"Pin a finding in the conversation, where Weavie shows it the moment you pin it. "
			+ "A finding pinned when you learn it is read while you work and not at the end. "
			+ "A finding is one thing you now know. Its title states it in one sentence and is all the user sees until they open it; the detail holds the evidence behind it. "
			+ "A finding's evidence can be more than text. 'path' is a call path: the code that runs, frame by frame, which the user steps through and opens at each line. "
			+ "'chart' and 'table' are data. Weavie draws each one in the finding, above 'detail'. "
			+ "Pinning the same id again replaces that finding, which is how you correct one that turned out wrong or add what you learned since. "
			+ "The user sees your 'change' sentence where you pinned again, and the finding is marked as updated. "
			+ "A pinned finding sits above your reply in the conversation, so don't repeat its content in your reply.",
		Object(new JsonObject {
			["id"] = Described(Text(), AgentBlockRules.IdRule + "."),
			["title"] = Described(Text(), "One sentence that states the finding. Always visible."),
			["detail"] = Described(Text(), "Markdown. The evidence behind it; closed until the user opens it."),
			["change"] = Described(Text(), "For an id that is already pinned, and required then: one sentence saying what this pin changes."),
			["path"] = Described(Object(new JsonObject {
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
				+ "and shows the frames as a stack with the code at each one."),
			["chart"] = Described(Chart(), "Evidence that is numbers over time or across categories, drawn in the finding."),
			["table"] = Described(Table(), "Evidence that is rows of data, drawn in the finding."),
		}, "id", "title")).ToJsonString();

	private StagedBlock StagePinFinding(JsonElement args, InflightCall call) =>
		StageBlock(args, call, PinFindingTool, AgentBlockJson.Default.AgentFindingRequest, request => {
			var current = call.Blocks.Find(request.Id);
			return (AgentBlockRules.Pin(request, current, _walkthroughs.Begin()),
				$"Finding '{request.Id}' is {(current is null ? "pinned" : "replaced, and the user is shown what changed")}. The user has it in front of them now, so don't restate what it says in your reply.");
		});
}
