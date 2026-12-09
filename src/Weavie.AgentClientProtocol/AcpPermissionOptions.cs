using System.Text.Json;
using System.Text.Json.Nodes;
using Weavie.Core.Json;

namespace Weavie.AgentClientProtocol;

/// <summary>Picks a <c>session/request_permission</c> answer from the options the agent offered.</summary>
internal static class AcpPermissionOptions {
	/// <summary>The agent's own reject option, preferring a one-time reject, or cancelled when it offers none.</summary>
	public static JsonObject Reject(JsonElement parameters) =>
		Answer(Options(parameters)
			.OrderBy(option => option.GetStringOrNull("kind") == "reject_once" ? 0 : 1)
			.FirstOrDefault(option => option.GetStringOrNull("kind") is "reject_once" or "reject_always"));

	/// <summary>The agent's one-time allow option, or null when it offers none; never an always-allow.</summary>
	public static JsonObject? AllowOnce(JsonElement parameters) =>
		Options(parameters).FirstOrDefault(option => option.GetStringOrNull("kind") == "allow_once").GetStringOrNull("optionId")
			is { } id ? AcpContent.Selected(id) : null;

	/// <summary>The strongest allow option the agent offered, or null when it offers none.</summary>
	public static JsonObject? Allow(JsonElement parameters) =>
		Options(parameters)
			.Where(option => option.GetStringOrNull("kind") is "allow_always" or "allow_once")
			.OrderBy(option => option.GetStringOrNull("kind") == "allow_always" ? 0 : 1)
			.Select(option => option.GetStringOrNull("optionId"))
			.FirstOrDefault(id => id is not null) is { } id ? AcpContent.Selected(id) : null;

	private static JsonObject Answer(JsonElement option) =>
		option.GetStringOrNull("optionId") is { } id ? AcpContent.Selected(id) : AcpContent.Cancelled();

	private static IEnumerable<JsonElement> Options(JsonElement parameters) =>
		parameters.ValueKind == JsonValueKind.Object && parameters.TryGetProperty("options", out var options)
			&& options.ValueKind == JsonValueKind.Array
				? options.EnumerateArray()
				: [];
}
