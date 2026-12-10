using Weavie.Core.Configuration;
using Weavie.Core.FileSystem;
using Weavie.Core.Mcp;

namespace Weavie.Core.Agents;

/// <summary>An agent provider that works in a worktree on short-lived processes, with no pane of its own.</summary>
public interface IAgentConsultProvider : IAgentProvider {
	/// <summary>Opens one throwaway session and returns its advertised controls; throws with the agent's reason.</summary>
	Task<IReadOnlyList<AgentControlAxis>> ProbeControlsAsync(CancellationToken ct);

	/// <summary>Runs one consult turn. Every non-cancellation failure is returned, never thrown.</summary>
	Task<AgentConsultOutcome> ConsultAsync(AgentConsultRequest request, CancellationToken ct);

	/// <summary>
	/// Opens a conversation with no pane: each turn runs on its own short-lived process, and a permission request is
	/// allowed when the user's setting allows them all and rejected otherwise. Throws with the agent's reason when it
	/// can't open or continue.
	/// </summary>
	Task<IHeadlessAgentConversation> OpenHeadlessAsync(AgentHeadlessOpening opening, CancellationToken ct);
}

/// <summary>What a headless conversation is opened with.</summary>
public sealed record AgentHeadlessOpening {
	/// <summary>The worktree the agent works in.</summary>
	public required string Workspace { get; init; }

	/// <summary>The owner's tools, turn context and key.</summary>
	public required AgentConversationBinding Binding { get; init; }

	/// <summary>The session's registry, which the agent reaches with the binding's credential.</summary>
	public required CapabilityRegistryHost Registry { get; init; }

	/// <summary>The session's output, in which the conversation has an identity and no rows.</summary>
	public required ConversationOutput Output { get; init; }

	/// <summary>The live settings, which say whether the agent's permission requests are allowed for the user.</summary>
	public required SettingsStore Settings { get; init; }

	/// <summary>The session filesystem, for a prompt's images.</summary>
	public required IFileSystem FileSystem { get; init; }

	/// <summary>Where the conversation reports its turns, so the session's status counts them.</summary>
	public required IAgentEventSink Events { get; init; }

	/// <summary>The agent's own id of the conversation to continue, or <see langword="null"/> for a new one.</summary>
	public required string? SessionId { get; init; }
}

/// <summary>A conversation with no pane; it ends when a turn fails, and <see cref="LastReply"/> says how a turn ended.</summary>
public interface IHeadlessAgentConversation : IAgentConversation {
	/// <summary>The agent's own id of the conversation, which a later process continues.</summary>
	string SessionId { get; }

	/// <summary>The agent's message after its last tool call in the latest turn, with the requests Weavie denied.</summary>
	string LastReply { get; }
}

/// <summary>One consult turn requested by an embedded agent.</summary>
public sealed record AgentConsultRequest {
	/// <summary>The worktree the consulted agent works in.</summary>
	public required string Workspace { get; init; }

	/// <summary>The provider-native model id, or empty to keep the agent's default.</summary>
	public required string Model { get; init; }

	/// <summary>The complete request; the consulted agent sees nothing else of the caller's conversation.</summary>
	public required string Prompt { get; init; }
}

/// <summary>The result of one consult turn.</summary>
public abstract record AgentConsultOutcome {
	/// <summary>The model that answered, or the requested id when no session opened.</summary>
	public required string ModelId { get; init; }

	/// <summary>The controls the consult session advertised; empty when no session opened.</summary>
	public required IReadOnlyList<AgentControlAxis> Controls { get; init; }
}

/// <summary>The consulted agent's final message.</summary>
public sealed record AgentConsultSuccess : AgentConsultOutcome {
	/// <summary>The agent message text after its last tool call.</summary>
	public required string Reply { get; init; }

	/// <summary>The titles of permission requests Weavie denied during the turn.</summary>
	public required IReadOnlyList<string> Denied { get; init; }

	/// <summary><paramref name="reply"/> followed by the requests Weavie <paramref name="denied"/>, when there were any.</summary>
	public static string WithDenied(string reply, IReadOnlyList<string> denied) {
		ArgumentNullException.ThrowIfNull(denied);
		return denied.Count == 0 ? reply : $"{reply}\n\n(Weavie denied: {string.Join("; ", denied)})".TrimStart();
	}
}

/// <summary>Why a consult produced no reply.</summary>
public sealed record AgentConsultFailure : AgentConsultOutcome {
	/// <summary>The user-facing cause.</summary>
	public required string Detail { get; init; }
}
