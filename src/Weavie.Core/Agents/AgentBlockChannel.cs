namespace Weavie.Core.Agents;

/// <summary>Where one caller's block tool calls go: the blocks it can read, and how an operation reaches the pane.</summary>
public abstract class AgentBlockChannel {
	/// <summary>Whether a conversation that can show blocks receives this caller's block calls.</summary>
	public abstract bool Bound { get; }

	/// <summary>The caller's conversation's current block <paramref name="id"/>.</summary>
	public abstract AgentBlock? Find(string id);

	/// <summary>The caller's conversation's dashboard row <paramref name="id"/>.</summary>
	public abstract AgentPaneMessage? Dashboard(string id);

	/// <summary>The title of dashboard <paramref name="dashboardId"/> as an operation not yet on screen will create it.</summary>
	public abstract string? StagedTitle(string dashboardId);

	/// <summary>
	/// Sends <paramref name="operation"/> on its way and returns the tool result. <paramref name="told"/> is what an agent
	/// whose own tool row becomes the block is told about it.
	/// </summary>
	public abstract string Submit(AgentBlockOperation operation, string told);
}

/// <summary>
/// Applies each block operation at once to a structured agent session's primary conversation. A call admitted before
/// its credential is revoked may still land; revoking waits for it, so none lands once the revocation returns.
/// <paramref name="live"/> refuses a call that starts after the revocation began.
/// </summary>
public sealed class DirectAgentBlocks(IStructuredAgentBlocks blocks, Func<bool> live) : AgentBlockChannel {
	/// <inheritdoc/>
	public override bool Bound => true;

	/// <inheritdoc/>
	public override AgentBlock? Find(string id) => blocks.Find(id);

	/// <inheritdoc/>
	public override AgentPaneMessage? Dashboard(string id) => blocks.Dashboard(id);

	/// <inheritdoc/>
	public override string? StagedTitle(string dashboardId) => null;

	/// <inheritdoc/>
	public override string Submit(AgentBlockOperation operation, string told) {
		ArgumentNullException.ThrowIfNull(operation);
		if (!live()) throw new AgentBlockException("The script's run is over; nothing changed");
		if (!blocks.Apply(operation)) throw new AgentBlockException("The conversation is restarting; nothing changed");
		return operation switch {
			AgentBlockOperation.Show => $"Block '{operation.Id}' is shown.",
			AgentBlockOperation.Pin => $"Finding '{operation.Id}' is pinned.",
			_ => $"Block '{operation.Id}' is updated.",
		};
	}
}
