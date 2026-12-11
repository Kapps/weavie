using Weavie.Core.Agents;
using Weavie.Core.Mcp;

namespace Weavie.Core.Sessions;

/// <summary>
/// The sessions on this host, as seen from one session or one of its side sessions. Bound to its caller
/// at construction, so every call comes from that caller by definition. See docs/specs/session-messaging.md.
/// </summary>
public interface ISessionPeers {
	/// <summary>The caller's own id.</summary>
	string SelfId { get; }

	/// <summary>The parent of a side session, or null for a top-level caller.</summary>
	string? ParentId { get; }

	/// <summary>The view bound to this session's side session <paramref name="conversationId"/>.</summary>
	ISessionPeers Side(string conversationId);

	/// <summary>Every session on this host, including the caller's own, and with <paramref name="includeSides"/> the loaded ones' side sessions.</summary>
	Task<IReadOnlyList<SessionPeer>> ListAsync(bool includeSides, CancellationToken ct);

	/// <summary>Every session deleted from this host's workspace, newest first, with who deleted it and why.</summary>
	IReadOnlyList<DeletedSession> Deleted();

	/// <summary>The last <paramref name="count"/> entries of <paramref name="sessionId"/>'s conversation.</summary>
	/// <exception cref="SessionPeerException">The session is unknown or its conversation can't be read.</exception>
	Task<SessionPeerTranscript> ReadAsync(string sessionId, int count, CancellationToken ct);

	/// <summary>Submits <paramref name="message"/> to <paramref name="sessionId"/>'s agent, attributed to the caller.</summary>
	/// <exception cref="SessionPeerException">The session can't receive messages; the message says why.</exception>
	Task<SessionPeerDelivery> SendAsync(string sessionId, string message, CancellationToken ct);
}

/// <summary>Whether a session can be sent a message now.</summary>
public enum SessionPeerReceive {
	/// <summary>Its agent takes messages now.</summary>
	Ready,

	/// <summary>It must be loaded first.</summary>
	NeedsLoad,

	/// <summary>Its agent can't take messages from other sessions.</summary>
	Unsupported,
}

/// <summary>
/// One session as listed to a peer: its <paramref name="Repo"/> root and the <paramref name="Worktree"/> its files
/// are in. A side session names its <paramref name="Parent"/> session and the
/// <paramref name="Prompt"/> that started it.
/// </summary>
public sealed record SessionPeer(
	string Id,
	string Title,
	string Repo,
	string Worktree,
	string ProviderId,
	bool Loaded,
	string Status,
	SessionPeerReceive Receive,
	string? Parent,
	string? Prompt);

/// <summary>The tail of a session's conversation.</summary>
public sealed record SessionPeerTranscript(string Id, string Title, int Total, IReadOnlyList<AgentTranscriptEntry> Entries);

/// <summary>A message accepted into a session's input queue, with that session's status at delivery.</summary>
public sealed record SessionPeerDelivery(string Id, string Status);

/// <summary>A peer request Weavie refused or could not complete; the message names the cause.</summary>
public sealed class SessionPeerException(string message) : Exception(message);

/// <summary>The peer view for servers that do not belong to a session.</summary>
public sealed class NoSessionPeers : ISessionPeers {
	/// <summary>The shared instance.</summary>
	public static readonly NoSessionPeers Instance = new();

	private NoSessionPeers() { }

	/// <inheritdoc/>
	public string SelfId => throw Unbound();

	/// <inheritdoc/>
	public string? ParentId => throw Unbound();

	/// <inheritdoc/>
	public ISessionPeers Side(string conversationId) => this;

	/// <inheritdoc/>
	public Task<IReadOnlyList<SessionPeer>> ListAsync(bool includeSides, CancellationToken ct) => throw Unbound();

	/// <inheritdoc/>
	public IReadOnlyList<DeletedSession> Deleted() => throw Unbound();

	/// <inheritdoc/>
	public Task<SessionPeerTranscript> ReadAsync(string sessionId, int count, CancellationToken ct) => throw Unbound();

	/// <inheritdoc/>
	public Task<SessionPeerDelivery> SendAsync(string sessionId, string message, CancellationToken ct) => throw Unbound();

	private static ToolUnavailableException Unbound() => new("This server does not belong to a session.");
}
