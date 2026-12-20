using System.Text.Json;
using System.Text.Json.Nodes;

namespace Weavie.FakeAcp;

internal sealed partial class FakeAcpAgent {
	private const string QuestionNotice = "Codex keeps working while you answer. Your answer continues the conversation.";

	private async Task LayoutQuestionAsync(CancellationToken ct) {
		const string question = "Which layout should I use?";
		var result = await AskChoiceAsync(question, question, ["Compact", "Spacious"], ct).ConfigureAwait(false);
		if (result.GetProperty("action").GetString() == "accept") {
			string? layout = result.GetProperty("content").GetProperty("question_0").GetString();
			VisibilityContent("agent_message_chunk", $"I’ll use the {layout?.ToLowerInvariant()} layout.", "layout");
		}
	}

	// A title-only question with a separate notice.
	private Task QuestionAsync(CancellationToken ct) => ChoiceQuestionAsync(
		QuestionNotice,
		"Given that distinction, what should “Current” show? Actual message replies will stay visible in either case.",
		[
			"Latest reasoning summary as one compact status row (recommended)",
			"All thinking since my latest message, as in mockup C",
		],
		ct);

	// Claude's single-question shape: the message is the whole question and the field title is a short header.
	private Task LongQuestionAsync(CancellationToken ct) => ChoiceQuestionAsync(
		string.Join('\n', [
			"I am about to publish this issue. Publish it?",
			"",
			"## What happened",
			"The card showed `## Expected` in the middle of a sentence.",
			"",
			"## Steps to reproduce",
			"1. Ask a question with several paragraphs.",
			"2. Look at the question card.",
			"",
			"See src/web/src/agent/agent-questions.css:1 for the styles.",
			"",
			"```",
			new string('x', 400),
			"```",
		]),
		"Publish?",
		["Publish", "Edit first"],
		ct);

	private async Task FindingInterviewAsync(CancellationToken ct) {
		for (int round = 1; round <= 3; round++) {
			string arguments = new JsonObject {
				["id"] = $"round-{round}",
				["title"] = $"Round {round} finding",
				["detail"] = round == 1 ? string.Join("\n\n", Enumerable.Range(1, 40).Select(n => $"Evidence {n}.")) : "Current evidence.",
			}.ToJsonString();
			await NarratedCallAsync(_sessionId!, "codex", "pinFinding", arguments, ct).ConfigureAwait(false);
			await ChoiceQuestionAsync($"Read the round {round} finding.", $"Continue round {round}?", ["Continue"], ct).ConfigureAwait(false);
		}
	}

	private async Task ChoiceQuestionAsync(string message, string title, string[] labels, CancellationToken ct) {
		var result = await AskChoiceAsync(message, title, labels, ct).ConfigureAwait(false);
		Message("question response: " + JsonSerializer.Serialize(result));
	}

	private Task<JsonElement> AskChoiceAsync(string message, string title, string[] labels, CancellationToken ct) {
		var choices = new JsonArray();
		foreach (string label in labels) choices.Add(new JsonObject { ["const"] = label, ["title"] = label });
		var schema = new JsonObject {
			["type"] = "object",
			["properties"] = new JsonObject {
				["question_0"] = new JsonObject { ["type"] = "string", ["title"] = title, ["oneOf"] = choices },
				["question_0_note"] = new JsonObject {
					["type"] = "string",
					["title"] = "Additional answer or note",
					["_meta"] = Air("customAnswer", true),
				},
			},
		};
		if (message == title) schema["description"] = QuestionNotice;
		return Connection().RequestAsync("elicitation/create", new JsonObject {
			["sessionId"] = _sessionId,
			["mode"] = "form",
			["message"] = message,
			["requestedSchema"] = schema,
		}, ct);
	}
}
