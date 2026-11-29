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
			+ "Pinning the same id again replaces that finding, which is how you correct one that turned out wrong. "
			+ "A pinned finding sits above your reply in the conversation, so don't repeat its content in your reply.",
		Object(new JsonObject {
			["id"] = Described(Text(), AgentBlockRules.IdRule + "."),
			["title"] = Described(Text(), "One sentence that states the finding. Always visible."),
			["detail"] = Described(Text(), "Markdown. The evidence behind it; closed until the user opens it."),
		}, "id", "title")).ToJsonString();

	private static StagedBlock StagePinFinding(JsonElement args, InflightCall call) =>
		StageBlock(args, call, PinFindingTool, AgentBlockJson.Default.AgentFindingRequest, request => {
			var current = call.Blocks.Find(request.Id);
			return (AgentBlockRules.Pin(request, current),
				$"Finding '{request.Id}' is {(current is null ? "pinned" : "replaced")}. The user has it in front of them now, so don't restate what it says in your reply.");
		});
}
