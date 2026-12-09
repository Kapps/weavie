namespace Weavie.Core.Agents;

/// <summary>The control values one session owns: what its conversation restores at every open and records as the user picks.</summary>
public interface IAgentSessionControls {
	/// <summary>What an opening conversation restores: the session's values, or what seeds a session that has none.</summary>
	AgentControlTargets Restore();

	/// <summary>
	/// The conversation finished restoring: <paramref name="opened"/> is what the agent reported before, <paramref name="live"/>
	/// what is in effect, and <paramref name="held"/> the axes a workflow stage holds, which are never the session's own.
	/// </summary>
	void Restored(IReadOnlyList<AgentControlAxis> opened, IReadOnlyList<AgentControlAxis> live, IReadOnlyCollection<string> held);

	/// <summary>The agent confirmed the user's pick of <paramref name="axis"/>, or switched it itself.</summary>
	void Picked(string axis, IReadOnlyList<AgentControlAxis> live, IReadOnlyCollection<string> held);

	/// <summary>The agent no longer offers the session's <paramref name="value"/> for <paramref name="axis"/>.</summary>
	void Dropped(string axis, string value);
}

/// <summary>Session controls for an agent that keeps none.</summary>
public static class AgentSessionControls {
	/// <summary>Restores nothing and records nothing.</summary>
	public static IAgentSessionControls None { get; } = new Empty();

	private sealed class Empty : IAgentSessionControls {
		public AgentControlTargets Restore() => AgentControlTargets.None;
		public void Restored(IReadOnlyList<AgentControlAxis> opened, IReadOnlyList<AgentControlAxis> live, IReadOnlyCollection<string> held) { }
		public void Picked(string axis, IReadOnlyList<AgentControlAxis> live, IReadOnlyCollection<string> held) { }
		public void Dropped(string axis, string value) { }
	}
}
