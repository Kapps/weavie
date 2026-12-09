using System.Text.Json;
using System.Text.Json.Nodes;

namespace Weavie.AgentClientProtocol;

/// <summary>Requests addressed to one provider session: the sender supplies the <c>sessionId</c>.</summary>
internal interface IAcpSessionRequests {
	/// <summary>Sends <paramref name="method"/> for this session and returns its result, or throws the agent's error.</summary>
	Task<JsonElement> RequestAsync(string method, JsonObject parameters, CancellationToken ct);
}
