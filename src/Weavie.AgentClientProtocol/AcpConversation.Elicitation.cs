using System.Text.Json;
using System.Text.Json.Nodes;
using Weavie.Core.Agents;
using static Weavie.AgentClientProtocol.AcpJson;

namespace Weavie.AgentClientProtocol;

internal sealed partial class AcpConversation {
	private static readonly JsonElement EmptyArray = JsonDocument.Parse("[]").RootElement;

	private JsonObject RequestInput(AcpClientRequest request) {
		string mode = RequiredString(request.Parameters, "mode", "elicitation request");
		if (mode == "url") {
			string elicitationId = RequiredString(request.Parameters, "elicitationId", "URL elicitation");
			string url = AcpElicitationSchema.RequireHttpUrl(RequiredString(request.Parameters, "url", "URL elicitation"));
			if (!_urlElicitations.TryAdd(elicitationId, request.Id)) {
				throw new AcpProtocolException($"ACP repeated outstanding URL elicitation id '{elicitationId}'.");
			}
			var urlPending = new AcpPendingRequest(request, "url", EmptyArray, SessionId(), TurnId(), $"request:{request.Id}");
			if (!_pendingRequests.TryAdd(request.Id, urlPending)) {
				_urlElicitations.TryRemove(elicitationId, out _);
				throw new AcpProtocolException($"ACP request id '{request.Id}' is already pending.");
			}
			try {
				PublishInputRequest(urlPending, new AgentPaneMessage {
					Type = "input-requested",
					ProviderId = Definition.Id,
					ItemId = $"request:{request.Id}",
					RequestId = request.Id,
					ItemType = "url",
					Summary = OptionalString(request.Parameters, "message") ?? "Open this link to continue",
					ResourceUri = url,
					Actions = [new AgentActionOption { Id = "accept", Label = "Open link", Kind = "open_url" }],
					Status = "pending",
				});
			} catch {
				_urlElicitations.TryRemove(elicitationId, out _);
				throw;
			}
			return DeferredClientResponse;
		}
		if (mode != "form" || !request.Parameters.TryGetProperty("requestedSchema", out var schema)) {
			throw new AcpProtocolException($"Unsupported ACP elicitation mode '{mode}'.");
		}
		var questions = AcpElicitationSchema.ReadQuestions(schema);
		var pending = new AcpPendingRequest(request, "input", schema.Clone(), SessionId(), TurnId(), $"request:{request.Id}");
		if (!_pendingRequests.TryAdd(request.Id, pending)) {
			throw new AcpProtocolException($"ACP request id '{request.Id}' is already pending.");
		}
		PublishInputRequest(pending, new AgentPaneMessage {
			Type = "input-requested",
			ProviderId = Definition.Id,
			ItemId = $"request:{request.Id}",
			RequestId = request.Id,
			ItemType = "elicitation",
			Summary = OptionalString(request.Parameters, "message") ?? "Input requested",
			Questions = questions,
			Status = "pending",
		});
		return DeferredClientResponse;
	}

	private void PublishInputRequest(AcpPendingRequest pending, AgentPaneMessage message) {
		Observe(new AgentInputRequested());
		Observe(new AgentInputResolved(RequiresUserInput: true));
		Emit(message with { ThreadId = pending.ThreadId, TurnId = pending.TurnId });
	}
}
