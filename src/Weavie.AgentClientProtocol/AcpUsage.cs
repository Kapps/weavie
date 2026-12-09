using System.Text.Json;
using Weavie.Core.Connectors;
using Weavie.Core.Inference;

namespace Weavie.AgentClientProtocol;

/// <summary>Reads the token usage a prompt result reports and the cost a <c>usage_update</c> reports.</summary>
internal static class AcpUsage {
	/// <summary>The usage on a <c>session/prompt</c> result, or null when the agent reported none.</summary>
	public static InferenceUsage? Read(JsonElement turn) {
		if (!turn.TryGetProperty("usage", out var usage) || usage.ValueKind != JsonValueKind.Object) return null;
		return new InferenceUsage {
			TotalTokens = Number(usage, "totalTokens"),
			ThoughtTokens = Number(usage, "thoughtTokens"),
			InputTokens = Number(usage, "inputTokens"),
			CachedInputTokens = Number(usage, "cachedReadTokens"),
			CachedWriteTokens = Number(usage, "cachedWriteTokens"),
			OutputTokens = Number(usage, "outputTokens"),
		};
	}

	/// <summary>The session's running cost on a <c>usage_update</c>, or null when it carries none.</summary>
	public static ConnectorCost? Cost(JsonElement update) =>
		update.TryGetProperty("cost", out var cost) && cost.ValueKind == JsonValueKind.Object
			&& cost.TryGetProperty("amount", out var amount) && amount.ValueKind == JsonValueKind.Number && amount.TryGetDecimal(out decimal price) && price >= 0
			&& cost.TryGetProperty("currency", out var currency) && currency.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(currency.GetString())
				? new ConnectorCost(price, currency.GetString()!)
				: null;

	private static long? Number(JsonElement parent, string property) =>
		parent.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Number
			&& value.TryGetInt64(out long result) && result >= 0
				? result
				: null;
}
