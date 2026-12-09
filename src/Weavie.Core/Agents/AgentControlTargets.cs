namespace Weavie.Core.Agents;

/// <summary>Control values to put in effect: values by axis id, and a model named apart because its axis id is the agent's.</summary>
/// <param name="Values">The values by provider axis id.</param>
/// <param name="Model">The model id for the agent's model axis, or <see langword="null"/> to leave <paramref name="Values"/> as they are.</param>
public sealed record AgentControlTargets(IReadOnlyDictionary<string, string> Values, string? Model) {
	/// <summary>No values.</summary>
	public static AgentControlTargets None { get; } = new(new Dictionary<string, string>(StringComparer.Ordinal), null);

	/// <summary>The values by axis id for an agent advertising <paramref name="axes"/>.</summary>
	public Dictionary<string, string> For(IEnumerable<AgentControlAxis> axes) {
		var values = new Dictionary<string, string>(Values, StringComparer.Ordinal);
		if (Model is not null && AgentControlRules.ModelAxis(axes) is { } axis) values[axis.Id] = Model;
		return values;
	}
}
