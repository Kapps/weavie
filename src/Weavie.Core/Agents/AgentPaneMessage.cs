namespace Weavie.Core.Agents;

/// <summary>Evidence saved for a finding when its exact revision is unknown.</summary>
public sealed record AgentSavedFinding(string Key, string Title);

/// <summary>A provider-neutral update for Weavie's native agent pane.</summary>
public sealed record AgentPaneMessage {
	/// <summary>The web-facing message kind.</summary>
	public required string Type { get; init; }

	/// <summary>The provider id that produced the update.</summary>
	public required string ProviderId { get; init; }

	/// <summary>The current provider thread id, when known.</summary>
	public string? ThreadId { get; init; }

	/// <summary>Whether this update belongs to the session's primary thread, when reported.</summary>
	public bool? IsPrimaryThread { get; init; }

	/// <summary>The Weavie-owned conversation identity, when the update belongs to a nested conversation.</summary>
	public string? ConversationId { get; init; }

	/// <summary>The primary turn after which a nested conversation is rendered.</summary>
	public string? AnchorTurnId { get; init; }

	/// <summary>The current provider turn id, when known.</summary>
	public string? TurnId { get; init; }

	/// <summary>The provider-recorded turn start as Unix milliseconds, when available.</summary>
	public long? StartedAtMs { get; init; }

	/// <summary>When a nested conversation's work ended, as Unix milliseconds.</summary>
	public long? CompletedAtMs { get; init; }

	/// <summary>The item id associated with this update, when any.</summary>
	public string? ItemId { get; init; }

	/// <summary>The provider's message identity for a completed agent message, when reported.</summary>
	public string? MessageId { get; init; }

	/// <summary>The provider request id associated with an interactive pane item, when any.</summary>
	public string? RequestId { get; init; }

	/// <summary>The structured item kind, when any.</summary>
	public string? ItemType { get; init; }

	/// <summary>The authoritative item set associated with a level update, when any.</summary>
	public IReadOnlyList<string>? ItemIds { get; init; }

	/// <summary>The provider-neutral presentation category for this update.</summary>
	public string? Category { get; init; }

	/// <summary>A concise user-facing summary for list/card rendering.</summary>
	public string? Summary { get; init; }

	/// <summary>Streaming or final text content, when any.</summary>
	public string? Text { get; init; }

	/// <summary>A status value from the provider contract.</summary>
	public string? Status { get; init; }

	/// <summary>Whether the agent stopped on this agent message, so it is a reply and not a progress note.</summary>
	public bool? Final { get; init; }

	/// <summary>Normalized questions for an input request, when any.</summary>
	public IReadOnlyList<AgentInputQuestion>? Questions { get; init; }

	/// <summary>The answers submitted for an accepted input request, keyed by question id.</summary>
	public IReadOnlyDictionary<string, IReadOnlyList<string>>? Answers { get; init; }

	/// <summary>The exact provider-advertised actions for a permission, authentication, or elicitation request.</summary>
	public IReadOnlyList<AgentActionOption>? Actions { get; init; }

	/// <summary>File locations associated with this update.</summary>
	public IReadOnlyList<AgentPaneLocation>? Locations { get; init; }

	/// <summary>Structured diffs associated with this update.</summary>
	public IReadOnlyList<AgentPaneDiff>? Diffs { get; init; }

	/// <summary>Ordered rich content associated with a tool result.</summary>
	public IReadOnlyList<AgentPaneContent>? Content { get; init; }

	/// <summary>The parent conversation of a subagent, the parent tool call of a tool update, or the dashboard of a block row.</summary>
	public string? ParentItemId { get; init; }

	/// <summary>Whether a tool handed its work to a background task, so its liveness never holds the turn.</summary>
	public bool? Background { get; init; }

	/// <summary>The terminal referenced by a tool update, when any.</summary>
	public string? TerminalId { get; init; }

	/// <summary>The MIME type for inline media content.</summary>
	public string? MediaType { get; init; }

	/// <summary>Base64-encoded inline media content.</summary>
	public string? MediaData { get; init; }

	/// <summary>A linked resource URI associated with the content.</summary>
	public string? ResourceUri { get; init; }

	/// <summary>The block a block row shows; its data lives in the conversation's block store.</summary>
	public string? BlockId { get; init; }

	/// <summary>The immutable evidence captured by this pin or correction.</summary>
	public string? FindingRevision { get; init; }

	/// <summary>A separate snapshot kept while this part of the older journal survives.</summary>
	public AgentSavedFinding? SavedFinding { get; init; }

	/// <summary>Where a prompt or side conversation was asked from; the surface asked from reads it.</summary>
	public AgentAnchor? Anchor { get; init; }

	/// <summary>The review concept that requested this side conversation.</summary>
	public string? ReviewConceptId { get; init; }

	/// <summary>The editable plan file a plan review asks the user to approve.</summary>
	public string? PlanPath { get; init; }

	/// <summary>Who sent a submitted prompt, when the user did not type it; on a <c>workflow-question</c> row, whose question it is.</summary>
	public AgentTurnOrigin? Origin { get; init; }

	/// <summary>The workflow run a <c>workflow-run</c> row shows.</summary>
	public AgentWorkflowRunRow? Run { get; init; }

	/// <summary>The workflow visit a <c>workflow-visit</c> row shows.</summary>
	public AgentWorkflowVisitRow? Visit { get; init; }

}

/// <summary>One ordered rich-content block rendered from an agent tool result.</summary>
public sealed record AgentPaneContent {
	/// <summary>The stable ACP content-block kind.</summary>
	public required string Type { get; init; }

	/// <summary>Text carried by the block, when any.</summary>
	public string? Text { get; init; }

	/// <summary>The MIME type for inline binary content.</summary>
	public string? MediaType { get; init; }

	/// <summary>Base64-encoded inline binary content.</summary>
	public string? MediaData { get; init; }

	/// <summary>The resource URI carried by the block, when any.</summary>
	public string? ResourceUri { get; init; }

	/// <summary>The user-facing resource name, when any.</summary>
	public string? Name { get; init; }
}

/// <summary>One exact action advertised by an agent interaction.</summary>
public sealed record AgentActionOption {
	/// <summary>The opaque value echoed to the provider.</summary>
	public required string Id { get; init; }

	/// <summary>The user-facing action label.</summary>
	public required string Label { get; init; }

	/// <summary>The protocol hint for action presentation.</summary>
	public required string Kind { get; init; }
}

/// <summary>A file location reported by an agent tool.</summary>
public sealed record AgentPaneLocation {
	/// <summary>The absolute file path.</summary>
	public required string Path { get; init; }

	/// <summary>The optional one-based line number.</summary>
	public long? Line { get; init; }
}

/// <summary>A structured file diff reported by an agent tool.</summary>
public sealed record AgentPaneDiff {
	/// <summary>The absolute file path.</summary>
	public required string Path { get; init; }

	/// <summary>The file contents before the tool change, when supplied.</summary>
	public string? OldText { get; init; }

	/// <summary>The file contents after the tool change.</summary>
	public required string NewText { get; init; }
}
