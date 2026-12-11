namespace Weavie.Core.Agents;

/// <summary>What a new session's agent starts on: a role, a bare model with no role, or the provider's default role.</summary>
public sealed record AgentSeed {
	private AgentSeed(string? role, string? model) {
		Role = role;
		Model = model;
	}

	/// <summary>The provider's default role, or what the agent opens with when it has none.</summary>
	public static AgentSeed Default { get; } = new(null, null);

	/// <summary>The role to start on, or <see langword="null"/>.</summary>
	public string? Role { get; }

	/// <summary>The model to start on with no role, or <see langword="null"/>.</summary>
	public string? Model { get; }

	/// <summary>Starts on <paramref name="role"/>; <see langword="null"/> for the default role.</summary>
	public static AgentSeed OnRole(string? role) => role is null ? Default : new(role, null);

	/// <summary>Starts on <paramref name="model"/> with no role.</summary>
	public static AgentSeed OnModel(string model) {
		ArgumentException.ThrowIfNullOrEmpty(model);
		return new(null, model);
	}
}
