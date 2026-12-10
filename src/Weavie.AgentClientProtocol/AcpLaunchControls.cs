using System.Text.Json;
using System.Text.Json.Nodes;
using Weavie.Core.Agents;

namespace Weavie.AgentClientProtocol;

/// <summary>Agents that take a control's value at launch, so a restored session never opens on another one.</summary>
internal static class AcpLaunchControls {
	// codex-acp resumes a session on the model in CODEX_CONFIG and warns when that is not the recorded one.
	private static readonly Dictionary<string, (string Axis, string Variable, string Key)> Seeds = new(StringComparer.Ordinal) {
		["codex-acp"] = ("model", "CODEX_CONFIG", "model"),
	};

	/// <summary>
	/// Returns <paramref name="definition"/> launching on the value its seeded axis opens on: what a stage holds in
	/// <paramref name="held"/>, else what <paramref name="controls"/> restore.
	/// </summary>
	public static AcpAgentDefinition Apply(AcpAgentDefinition definition, AgentControlTargets controls, IReadOnlyDictionary<string, string> held) {
		if (!Seeds.TryGetValue(definition.Id, out var seed)) return definition;
		string? value = held.GetValueOrDefault(seed.Axis) ?? (seed.Axis == "model" ? controls.Model : null) ?? controls.Values.GetValueOrDefault(seed.Axis);
		if (value is null) return definition;
		// An empty recipe value is unset to the agent, and one that is not a JSON object is the agent's to reject.
		string declared = definition.Environment.GetValueOrDefault(seed.Variable, "");
		if (Parse(declared.Length == 0 ? "{}" : declared) is not { } config) return definition;
		config[seed.Key] = value;
		return definition with {
			Environment = new Dictionary<string, string>(definition.Environment, StringComparer.Ordinal) { [seed.Variable] = config.ToJsonString() },
		};
	}

	private static JsonObject? Parse(string json) {
		try {
			return JsonNode.Parse(json) as JsonObject;
		} catch (JsonException) {
			return null;
		}
	}
}
