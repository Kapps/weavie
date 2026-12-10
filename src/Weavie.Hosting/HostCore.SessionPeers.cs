using Weavie.Core.Agents;
using Weavie.Core.Sessions;
using Weavie.Hosting.Messaging;

namespace Weavie.Hosting;

// One session's view of the sessions on this host, side sessions included. See docs/specs/session-messaging.md.
public sealed partial class HostCore {
	private Task<IReadOnlyList<SessionPeer>> ListSessionPeersAsync(bool includeSides, CancellationToken ct) =>
		_ui.InvokeAsync(() => Task.FromResult<IReadOnlyList<SessionPeer>>([.. BuildSessionCatalog().SelectMany(entry => {
			var peer = new SessionPeer(
				entry.Id,
				entry.Title,
				entry.Repo,
				entry.Worktree,
				entry.ProviderId,
				entry.Loaded,
				entry.Status,
				entry.AgentSurface != "structured" ? SessionPeerReceive.Unsupported
					: entry.Loaded ? SessionPeerReceive.Ready
					: SessionPeerReceive.NeedsLoad,
				Parent: null,
				Prompt: null);
			return includeSides && _sessions?.Find(entry.Id)?.Session?.Agent.SideConversations is { } sides
				? sides.Asides.Select(side => peer with {
					Id = SideId(entry.Id, side.Id),
					Title = SideTitle(entry.Title, side),
					Status = StatusName(side.Running ? SessionStatus.Working : SessionStatus.Idle),
					Parent = entry.Id,
					Prompt = side.Prompt,
				}).Prepend(peer)
				: [peer];
		})]), ct);

	private async Task<SessionPeerTranscript> ReadSessionPeerAsync(string sessionId, int count, CancellationToken ct) {
		var (slot, side) = RequirePeer(sessionId);
		string title = SessionName.Title(slot.Label);
		IReadOnlyList<AgentTranscriptEntry> entries;
		if (side is not null) {
			(title, entries) = await _ui.InvokeAsync(() => {
				var session = RequireLoaded(slot);
				var aside = RequireSide(session, side);
				var view = session.Agent.Output.View(slot.AgentProviderId, side);
				var rows = view.Rows;
				var transcript = AgentTranscript.FromPaneJournal(rows, [.. rows.Where(AgentBlockReferences.IsBlockRow)
					.Select(row => view.Block(row.BlockId!)).OfType<AgentBlock>()
					.Select(block => new AgentBlockState(slot.AgentProviderId, side, block))]);
				return Task.FromResult((SideTitle(title, aside), transcript));
			}, ct).ConfigureAwait(false);
			return new(sessionId, title, entries.Count, [.. entries.TakeLast(count)]);
		}
		try {
			entries = await Task.Run(
				() => _agentProviders.RequireAvailable(slot.AgentProviderId).ReadTranscript(slot.WorktreePath),
				ct).ConfigureAwait(false);
		} catch (Exception ex) when (ex is InvalidOperationException or IOException or InvalidDataException) {
			throw new SessionPeerException($"Couldn't read session '{slot.Id}': {ex.Message}");
		}
		return new(slot.Id, title, entries.Count, [.. entries.TakeLast(count)]);
	}

	private async Task<SessionPeerDelivery> SendSessionPeerAsync(
		SessionAddress source,
		string? sourceSide,
		string sessionId,
		string message,
		CancellationToken ct) {
		var (slot, side) = RequirePeer(sessionId);
		bool sameSession = slot.Id == source.Slot;
		if (sameSession && side == sourceSide) throw new SessionPeerException("A session can't message itself.");
		var sender = sameSession ? slot : await CurrentSourceAsync(source, ct).ConfigureAwait(false) ?? throw SenderGone();
		return await GatedAsync(slot.Lifecycle, () => _ui.InvokeAsync(() => {
			if (sameSession && slot.Session?.Address != source) throw SenderGone();
			if (!ReferenceEquals(_sessions?.Find(slot.Id), slot)) throw UnknownPeer(sessionId);
			var target = RequireLoaded(slot);
			if (target.Agent.Structured is not { } structured) {
				throw new SessionPeerException(
					$"Session '{slot.Id}' runs {target.Agent.Provider.Name} in a terminal, which can't take messages from other sessions.");
			}
			if (_drainInputFrozen) throw new SessionPeerException("Agent input is paused while Weavie restarts.");
			string title = SessionName.Title(sender.Label);
			var from = sourceSide is null ? new AgentTurnOrigin.Session(sender.Id, title)
				: new(SideId(sender.Id, sourceSide), SideTitle(title, RequireSide(RequireLoaded(sender), sourceSide)));
			var submission = AgentTurnSubmission.Prompt(message) with { Origin = from };
			if (side is null) {
				structured.Submit(submission);
				return Task.FromResult(new SessionPeerDelivery(slot.Id, StatusName(target.Status.Status)));
			}
			try {
				RequireSide(target, side);
				target.Agent.SideConversations!.ReplyAside(side, submission);
			} catch (InvalidOperationException ex) {
				throw new SessionPeerException($"Session '{sessionId}' can't take the message: {ex.Message}");
			}
			return Task.FromResult(new SessionPeerDelivery(sessionId, StatusName(SessionStatus.Working)));
		}, ct), ct).ConfigureAwait(false);
	}

	// A side session uses its parent id, '#', and its conversation id. A session's own id takes precedence.
	private (SessionSlot Slot, string? Side) RequirePeer(string id) {
		if (_sessions?.Find(id) is { } slot) return (slot, null);
		int at = id.LastIndexOf('#');
		return at > 0 && _sessions?.Find(id[..at]) is { } parent ? (parent, id[(at + 1)..]) : throw UnknownPeer(id);
	}

	private static string SideId(string sessionId, string conversationId) => $"{sessionId}#{conversationId}";

	private static string SideTitle(string sessionTitle, AgentAside side) => $"{sessionTitle} {side.Label}";

	private static HostSession RequireLoaded(SessionSlot slot) => slot.Session
		?? throw new SessionPeerException($"Session '{slot.Id}' isn't loaded. Load it with weavie.session.load (id '{slot.Id}') first.");

	private AgentAside RequireSide(HostSession session, string side) =>
		session.Agent.SideConversations?.Asides.FirstOrDefault(aside => aside.Id == side) ?? throw UnknownPeer(SideId(session.SlotId, side));

	private static SessionPeerException SenderGone() => new("The sending session no longer exists.");

	private SessionPeerException UnknownPeer(string sessionId) => new(NoSuchSession(sessionId));

	/// <summary>The peer view owned by the session at <paramref name="self"/>, or by its side session <paramref name="side"/>.</summary>
	private sealed class BoundSessionPeers(HostCore core, SessionAddress self, string? side) : ISessionPeers {
		public string SelfId => side is null ? self.Slot : SideId(self.Slot, side);

		public string? ParentId => side is null ? null : self.Slot;

		public ISessionPeers Side(string conversationId) => new BoundSessionPeers(core, self, conversationId);

		public Task<IReadOnlyList<SessionPeer>> ListAsync(bool includeSides, CancellationToken ct) => core.ListSessionPeersAsync(includeSides, ct);

		public IReadOnlyList<DeletedSession> Deleted() => core._deletedSessions.All();

		public Task<SessionPeerTranscript> ReadAsync(string sessionId, int count, CancellationToken ct) =>
			core.ReadSessionPeerAsync(sessionId, count, ct);

		public Task<SessionPeerDelivery> SendAsync(string sessionId, string message, CancellationToken ct) =>
			core.SendSessionPeerAsync(self, side, sessionId, message, ct);
	}
}
