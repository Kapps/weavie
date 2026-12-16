using System.Text.Json.Nodes;
using Weavie.Core.Agents;
using Weavie.Core.Mcp;

namespace Weavie.AgentClientProtocol;

internal sealed partial class AcpConversation {
	private PreparedPrompt BuildPrompt(AgentTurnSubmission submission) {
		var blocks = new List<JsonNode>();
		var images = new List<SubmittedImage>();
		if (submission.Kind == AgentTurnSubmissionKind.ProviderCommand) {
			lock (_gate) {
				blocks.Add(AcpContent.Text(CanonicalCommandText(submission.Text, ResolveProviderCommandLocked(submission.CommandName).Name)));
			}
			// The command stays the first block, which is how agents recognize it; images and context may follow it.
			AddImages(submission, blocks, images);
			if (submission.CarriesTurnContext && _binding.TurnContext.Compose() is { Length: > 0 } stage) {
				blocks.Add(AcpContent.AssistantText(stage));
			}
			return new([.. blocks], images);
		}

		if (EmbeddedAgentGuidance.TurnOrigin(submission.Origin) is { } origin) blocks.Add(AcpContent.AssistantText(origin));
		bool includesGuidance = false;
		if (submission.Kind == AgentTurnSubmissionKind.McpPrompt) {
			var prompt = McpPromptCatalog.Require(submission.CommandName);
			blocks.Add(AcpContent.Text(prompt.Text));
			string details = submission.Text[(prompt.Name.Length + 1)..].Trim();
			if (details.Length > 0) blocks.Add(AcpContent.Text(details));
		} else if (submission.Text.Length > 0) {
			blocks.Add(AcpContent.Text(submission.Text));
		}
		AddImages(submission, blocks, images);
		foreach (var selection in submission.Attachments.OfType<AgentInputAttachment.Selection>()) {
			blocks.Add(AcpContent.Text($"Attached selection ({selection.Label}):\n{selection.Text}"));
		}
		// The user's own words and the user's workflow's turns, so a message from another session or a script carries none; only the pane's own conversation is asked to pin.
		// A slash command stays the last text block, which is how Claude recognizes one it runs itself; a bundled prompt is sent as its text.
		if (submission.Origin is AgentTurnOrigin.User or AgentTurnOrigin.Workflow && (submission.Kind == AgentTurnSubmissionKind.McpPrompt || !submission.Text.StartsWith('/'))
			&& AgentPromptPreferences.Compose(_context.Settings, _spec.Role == AcpConversationRole.Primary) is { } preferences) {
			blocks.Add(AcpContent.Text(preferences));
		}

		if (_features.EmbeddedContext) {
			lock (_gate) includesGuidance = !_guidanceSent;
			if (includesGuidance) {
				blocks.Add(AcpContent.AssistantResource(
					"weavie://instructions",
					EmbeddedAgentGuidance.ComposeForPane(_context.Runtime, _context.ScriptLibrary)));
			}
			if (!_spec.Seed.Continuation.FreshAside && _context.Editor.Active is { } editor) {
				string selection = $"Active file: {editor.FilePath}\n"
					+ $"Language: {editor.LanguageId ?? "unknown"}\n"
					+ $"Selection: {editor.Selection.Start.Line + 1}:{editor.Selection.Start.Character + 1}"
					+ $"-{editor.Selection.End.Line + 1}:{editor.Selection.End.Character + 1}\n"
					+ editor.SelectedText;
				string path = Path.GetFullPath(editor.FilePath);
				string uri = new UriBuilder(Uri.UriSchemeFile, string.Empty) { Path = path }.Uri.AbsoluteUri;
				blocks.Add(AcpContent.AssistantResource(uri + "#selection", selection));
			}
		}
		if (includesGuidance) {
			lock (_gate) _guidanceSent = true;
		}

		if (_spec.Role == AcpConversationRole.Side) {
			blocks.Add(AcpContent.AssistantText(_spec.Seed.Continuation.FreshAside
				? EmbeddedAgentGuidance.FreshAsideInstructions : EmbeddedAgentGuidance.SideConversationInstructions));
		} else if (_binding.TurnContext.Compose() is { Length: > 0 } turnContext) {
			blocks.Add(AcpContent.AssistantText(turnContext));
		}

		return new([.. blocks], images);
	}

	private void RequireImageSupport(AgentTurnSubmission submission) {
		if (submission.Attachments.OfType<AgentInputAttachment.Image>().Any() && !_features.Images) {
			throw new AcpProtocolException($"{Definition.Name} does not accept image prompts.");
		}
	}

	private void AddImages(AgentTurnSubmission submission, List<JsonNode> blocks, List<SubmittedImage> images) {
		RequireImageSupport(submission);
		foreach (var attachment in submission.Attachments.OfType<AgentInputAttachment.Image>()) {
			var image = new SubmittedImage(attachment.Id, attachment.Mime,
				Convert.ToBase64String(_context.FileSystem.ReadAllBytes(attachment.Path)));
			images.Add(image);
			blocks.Add(AcpContent.Image(image.MediaType, image.Data));
		}
	}

	private IEnumerable<AgentPaneMessage> SubmissionRows(AgentTurnSubmission submission, string type, IReadOnlyList<SubmittedImage> images) {
		if (submission.Text.Length > 0) {
			yield return new AgentPaneMessage {
				Type = type,
				ProviderId = Definition.Id,
				ThreadId = SessionId(),
				TurnId = TurnId(),
				ItemId = submission.Id,
				Text = submission.Text,
				Origin = submission.Origin.Recorded,
				Anchor = submission.Anchor,
			};
		}
		foreach (var selection in submission.Attachments.OfType<AgentInputAttachment.Selection>()) {
			yield return new AgentPaneMessage {
				Type = "user-selection",
				ProviderId = Definition.Id,
				ThreadId = SessionId(),
				TurnId = TurnId(),
				ItemId = selection.Id,
				Summary = selection.Label,
				Text = selection.Text,
				Status = "submitted",
			};
		}
		foreach (var image in images) {
			yield return new AgentPaneMessage {
				Type = "user-image",
				ProviderId = Definition.Id,
				ThreadId = SessionId(),
				TurnId = TurnId(),
				ItemId = image.Id,
				MediaType = image.MediaType,
				MediaData = image.Data,
				Status = "submitted",
			};
		}
	}

	private sealed record SubmittedImage(string Id, string MediaType, string Data);
	private sealed record PreparedPrompt(JsonArray Blocks, IReadOnlyList<SubmittedImage> Images);
}
