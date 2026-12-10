using Weavie.Core.Configuration;
using Weavie.Core.Editor;
using Weavie.Core.FileSystem;
using Weavie.Core.Mcp;
using Weavie.Scripts;

namespace Weavie.Core.Agents;

/// <summary>Provider features that Weavie may expose without guessing or silently degrading.</summary>
[Flags]
public enum AgentProviderCapabilities {
	/// <summary>The provider runs in the compatibility PTY pane.</summary>
	Terminal = 1,

	/// <summary>The provider connects to the standard Weavie capability registry.</summary>
	CapabilityRegistry = 2,

	/// <summary>The provider supplies IDE editor and diff integration.</summary>
	Ide = 4,

	/// <summary>The provider emits lifecycle and tool events.</summary>
	Events = 8,

	/// <summary>The provider reports its edit disposition.</summary>
	EditDisposition = 16,

	/// <summary>The provider renders through Weavie's structured native agent pane rather than a PTY.</summary>
	StructuredPane = 32,
}

/// <summary>Stable identity and capability metadata for an agent provider.</summary>
public sealed record AgentProviderInfo {
	/// <summary>The persistence-safe provider id.</summary>
	public required string Id { get; init; }

	/// <summary>The user-facing provider name.</summary>
	public required string Name { get; init; }

	/// <summary>The explicitly supported provider features.</summary>
	public required AgentProviderCapabilities Capabilities { get; init; }

	/// <summary>Whether this provider may be selected for a live session.</summary>
	public required bool Available { get; init; }

	/// <summary>The user-facing reason this provider is unavailable, when <see cref="Available"/> is false.</summary>
	public string? UnavailableReason { get; init; }

	/// <summary>A user-facing problem that doesn't block selection, e.g. the provider's executable wasn't found.</summary>
	public string? Warning { get; init; }
}

/// <summary>Required provider-neutral dependencies for one worktree-scoped agent session.</summary>
public sealed record AgentSessionContext {
	/// <summary>The session-owned output ledger shared by all visible conversations.</summary>
	public required ConversationOutput Output { get; init; }

	/// <summary>The live settings store.</summary>
	public required SettingsStore Settings { get; init; }

	/// <summary>The worktree root.</summary>
	public required string Workspace { get; init; }

	/// <summary>The session filesystem.</summary>
	public required IFileSystem FileSystem { get; init; }

	/// <summary>The standard capability registry already started for this session.</summary>
	public required CapabilityRegistryHost Registry { get; init; }

	/// <summary>The provider's diff presentation surface.</summary>
	public required IDiffPresenter DiffPresenter { get; init; }

	/// <summary>The live editor context exposed to the provider.</summary>
	public required EditorStore Editor { get; init; }

	/// <summary>The host runtime identity.</summary>
	public required HostRuntimeInfo Runtime { get; init; }

	/// <summary>The session's script library, listed in each conversation's instructions.</summary>
	public required ScriptLibrary ScriptLibrary { get; init; }

	/// <summary>The control values this session owns across its conversations.</summary>
	public required IAgentSessionControls Controls { get; init; }

	/// <summary>The synchronous normalized event sink.</summary>
	public required IAgentEventSink Events { get; init; }

	/// <summary>The rail/session id this provider instance belongs to.</summary>
	public required Func<string> CurrentSessionId { get; init; }

	/// <summary>The host-owned visible terminal used for standard ACP terminal authentication.</summary>
	public required IAgentAuthenticationTerminal AuthenticationTerminal { get; init; }

	/// <summary>Creates main and independent conversation bindings over the session's registry.</summary>
	public required AgentConversationBindings Bindings { get; init; }

}

/// <summary>Creates provider sessions without exposing provider protocols to the host composition.</summary>
public interface IAgentProvider {
	/// <summary>The provider identity.</summary>
	AgentProviderInfo Info { get; }

	/// <summary>The provider's id for the saved main conversation of <paramref name="workspace"/>, or <see langword="null"/>.</summary>
	string? ConversationId(string workspace);

	/// <summary>
	/// Sets the main conversation the next session on <paramref name="workspace"/> opens: the provider's
	/// <paramref name="conversationId"/>, or a fresh one when it is <see langword="null"/>.
	/// </summary>
	void SetConversation(string workspace, string? conversationId);

	/// <summary>Reads this provider's saved primary conversation for <paramref name="workspace"/>, loaded or not.</summary>
	/// <exception cref="InvalidOperationException">The provider cannot read conversations; the message says why.</exception>
	/// <exception cref="IOException">The saved conversation could not be read.</exception>
	/// <exception cref="InvalidDataException">The saved conversation is malformed.</exception>
	IReadOnlyList<AgentTranscriptEntry> ReadTranscript(string workspace);

	/// <summary>Creates one live provider session.</summary>
	IAgentSession CreateSession(AgentSessionContext context);
}
