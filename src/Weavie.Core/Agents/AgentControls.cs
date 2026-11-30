using Weavie.Core.Mcp;

namespace Weavie.Core.Agents;

/// <summary>One selectable value for a provider-owned session configuration option.</summary>
public sealed record AgentControlOption {
	/// <summary>The value echoed back to <see cref="IStructuredAgentControls.SetControl"/> when picked.</summary>
	public required string Id { get; init; }

	/// <summary>The user-facing label.</summary>
	public required string Label { get; init; }

	/// <summary>Optional one-line description shown under the label.</summary>
	public string? Description { get; init; }

	/// <summary>Optional provider-owned group label for clustered selector values.</summary>
	public string? Group { get; init; }
}

/// <summary>One ordered provider-owned session configuration option.</summary>
public sealed record AgentControlAxis {
	/// <summary>The provider-opaque axis key the web echoes back verbatim (e.g. <c>sandbox</c>).</summary>
	public required string Id { get; init; }

	/// <summary>The user-facing axis name, e.g. "Sandbox".</summary>
	public required string Label { get; init; }

	/// <summary>The optional provider description shown with the control.</summary>
	public string? Description { get; init; }

	/// <summary>The provider's semantic category, used only for presentation ordering.</summary>
	public string? Category { get; init; }

	/// <summary>The option shape: <c>select</c> or <c>boolean</c>.</summary>
	public required string Kind { get; init; }

	/// <summary>The current option id.</summary>
	public required string Value { get; init; }

	/// <summary>The current option's label, shown in the status line.</summary>
	public required string ValueLabel { get; init; }

	/// <summary>The choices offered when the axis is opened.</summary>
	public required IReadOnlyList<AgentControlOption> Options { get; init; }

}

/// <summary>The semantic action owned by one slash-menu entry.</summary>
public enum AgentSlashEntryKind {
	/// <summary>A Weavie command handled by Core or the web client.</summary>
	WeavieCommand,

	/// <summary>A command from the provider's latest ACP command catalog.</summary>
	ProviderCommand,

	/// <summary>A bundled MCP prompt resolved by Weavie.</summary>
	McpPrompt,
}

/// <summary>One typed slash-menu action.</summary>
public sealed record AgentSlashEntry {
	/// <summary>A stable id, unique within the menu.</summary>
	public required string Id { get; init; }

	/// <summary>The name shown after the leading slash, e.g. "model" or a skill name.</summary>
	public required string Name { get; init; }

	/// <summary>A one-line description shown beside the name.</summary>
	public required string Description { get; init; }

	/// <summary>Whether accepting the row dispatches Weavie or invokes the provider command.</summary>
	public required AgentSlashEntryKind Kind { get; init; }

	/// <summary>The command dispatched for a <see cref="AgentSlashEntryKind.WeavieCommand"/> entry.</summary>
	public string? CommandId { get; init; }

	/// <summary>The provider's optional hint for the command's unstructured input.</summary>
	public string? InputHint { get; init; }

	/// <summary>The command argument populated from free-form input for a Weavie-owned entry.</summary>
	public string? InputName { get; init; }
}

/// <summary>The provider-neutral control + slash surface for one structured-agent session, pushed to the web.</summary>
public sealed record AgentControlState {
	/// <summary>Whether provider initialization has established the current command surface.</summary>
	public required bool Ready { get; init; }

	/// <summary>Whether the primary conversation can rewind to before an earlier prompt right now.</summary>
	public required bool Rewindable { get; init; }

	/// <summary>The provider-owned configuration options, in the provider's order.</summary>
	public required IReadOnlyList<AgentControlAxis> Axes { get; init; }

	/// <summary>The slash-menu entries offered when the composer starts with a slash.</summary>
	public required IReadOnlyList<AgentSlashEntry> Slash { get; init; }
}

/// <summary>Composes Weavie-owned actions with the provider's authoritative slash-command snapshot.</summary>
public static class AgentControlCommands {
	/// <summary>The client-owned command that abandons the current provider conversation and starts fresh.</summary>
	public static AgentSlashEntry ClearConversation { get; } = new() {
		Id = "weavie:clear",
		Name = "clear",
		Description = "Clear the transcript and start a fresh conversation",
		Kind = AgentSlashEntryKind.WeavieCommand,
		CommandId = Commands.CoreCommands.ClearAgentConversation,
	};

	/// <summary>Asks a context-preserving question outside the primary provider transcript.</summary>
	public static AgentSlashEntry AskAside { get; } = new() {
		Id = "weavie:btw",
		Name = "btw",
		Description = "Ask from the current context without adding to the main conversation",
		Kind = AgentSlashEntryKind.WeavieCommand,
		CommandId = Commands.CoreCommands.AskAgentAside,
		InputHint = "question",
		InputName = "question",
	};

	/// <summary>Asks an unrelated question in a fresh provider session.</summary>
	public static AgentSlashEntry FreshAside { get; } = AskAside with {
		Id = "weavie:aside",
		Name = "aside",
		Description = "Ask an unrelated question in a fresh context",
		CommandId = Commands.CoreCommands.AskAgentFreshAside,
	};

	/// <summary>Rewinds the conversation to just before the latest prompt.</summary>
	public static AgentSlashEntry Rewind { get; } = new() {
		Id = "weavie:rewind",
		Name = "rewind",
		Description = "Rewind the conversation to before your last prompt",
		Kind = AgentSlashEntryKind.WeavieCommand,
		CommandId = Commands.CoreCommands.RewindAgentConversation,
	};

	/// <summary>Adds built-ins to one provider snapshot, with Weavie semantics winning name collisions.</summary>
	public static IReadOnlyList<AgentSlashEntry> ComposeSlash(
		IReadOnlyList<AgentSlashEntry> providerCommands,
		bool ready,
		bool forkable,
		bool rewindable) {
		ArgumentNullException.ThrowIfNull(providerCommands);
		AgentSlashEntry[] local = [
			ClearConversation,
			.. ready ? [FreshAside] : Array.Empty<AgentSlashEntry>(),
			.. forkable ? [AskAside] : Array.Empty<AgentSlashEntry>(),
			.. rewindable ? [Rewind] : Array.Empty<AgentSlashEntry>(),
			.. McpPromptCatalog.All.Select(prompt => new AgentSlashEntry {
				Id = "mcp:weavie:" + prompt.Name,
				Name = prompt.Name,
				Description = prompt.Description,
				Kind = AgentSlashEntryKind.McpPrompt,
			}),
		];
		var names = local.Select(entry => entry.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
		return [.. local, .. providerCommands.Where(entry => !names.Contains(entry.Name))];
	}
}
