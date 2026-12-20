using Weavie.Core.Agents;
using Weavie.Core.Processes;

namespace Weavie.Core.Sessions;

/// <summary>
/// Derives a session's <see cref="SessionStatus"/> from the embedded Claude's hook stream (events + gate
/// decisions) and its <see cref="ProcessSupervisor"/> state. Thread-safe: hook and supervisor events arrive on
/// different threads, so handlers of <see cref="Changed"/> must marshal to the UI thread before rendering.
/// </summary>
public sealed class SessionStatusMachine {
	private readonly Lock _gate = new();
	private readonly Lock _deliveryGate = new();
	private SessionStatus _status = SessionStatus.Starting;
	private SessionStatus _primaryStatus = SessionStatus.Starting;
	private readonly Dictionary<string, SessionStatus> _conversationStatuses = new(StringComparer.Ordinal);
	private bool _backgroundRunning;
	private bool _scriptsLive;
	private bool _scriptsLiveAtTurnStart;
	private bool _workflowHandOff;
	private bool _workflowTurnSending;
	private bool _restingOnHandOff;
	private long _version;
	private long _deliveredVersion;
	private SessionStatus _delivered = SessionStatus.Starting;
	private SessionStatus? _handOffFrom;

	/// <summary>Raised (off the UI thread) when the status changes, carrying the change.</summary>
	public event Action<SessionStatusChange>? Changed;

	/// <summary>The current status.</summary>
	public SessionStatus Status => Snapshot().Status;

	/// <summary>Reads the status and the revision of its most recent change together.</summary>
	public (SessionStatus Status, long Revision) Snapshot() {
		lock (_gate) {
			return (_status, _version);
		}
	}

	/// <summary>Whether a status transition counts as the agent starting or finishing work.</summary>
	public static bool MarksLastActive(SessionStatus prior, SessionStatus next) => IsActive(prior) || IsActive(next);

	private static bool IsActive(SessionStatus status) => status is SessionStatus.Working or SessionStatus.NeedsInput;

	/// <summary>Feeds a normalized agent event into the machine.</summary>
	public void Observe(AgentEvent value) {
		ArgumentNullException.ThrowIfNull(value);
		Apply(() => {
			if (EndsTurnSending(value is AgentConversationEvent { Value: var inner } ? inner : value)) _workflowTurnSending = false;
			if (value is AgentConversationEvent conversation) {
				var current = _conversationStatuses.GetValueOrDefault(conversation.ConversationId, SessionStatus.Idle);
				_conversationStatuses[conversation.ConversationId] = NextStatus(current, conversation.Value) ?? current;
			} else if (value is AgentConversationRemoved removed) {
				_conversationStatuses.Remove(removed.ConversationId);
			} else if (value is AgentBackgroundChanged background) {
				_backgroundRunning = background.Running;
			} else _primaryStatus = NextStatus(_primaryStatus, value) ?? _primaryStatus;
		});
	}

	// The agent took a sent turn, dropped it, or started over without it.
	private static bool EndsTurnSending(AgentEvent value) => value is AgentPromptSubmitted or AgentSubmissionsDropped
		or AgentConversationRemoved or AgentRuntimeFailed or AgentSessionStarted { Source: not "compact" };

	private static SessionStatus? NextStatus(SessionStatus current, AgentEvent value) =>
		current == SessionStatus.Error
			&& value is not AgentSessionStarted
			&& value is not AgentProcessChanged { Change.State: SupervisorState.Running }
			? null
			: value switch {
				AgentRuntimeFailed => SessionStatus.Error,
				AgentPromptSubmitted => SessionStatus.Working,
				AgentToolEvent tool => tool.RequiresUserInput ? SessionStatus.NeedsInput : SessionStatus.Working,
				AgentNotification notification => ClassifyNotification(notification, current),
				// A turn ending with a pending wakeup / in-flight background task is idle-but-not-done: it will
				// resume itself, so it settles to Waiting (which holds the update drain) rather than Idle.
				AgentTurnStopped stopped => stopped.WillResume ? SessionStatus.Waiting : SessionStatus.Idle,
				// A mid-turn auto-compact also fires SessionStart (source=compact); only the other sources
				// (startup/resume/clear) mean claude is up and waiting.
				AgentSessionStarted started when started.Source != "compact" => SessionStatus.Idle,
				AgentPermissionResolved permission => permission.RequiresUserInput
					? SessionStatus.NeedsInput
					: SessionStatus.Working,
				AgentInputRequested or AgentInputResolved { RequiresUserInput: true } => SessionStatus.NeedsInput,
				// An asynchronous question can outlive the turn that asked it.
				AgentInputResolved { WorkContinues: true } => SessionStatus.Working,
				AgentInputResolved input => input.HasBackgroundWork ? SessionStatus.Waiting : SessionStatus.Idle,
				AgentProcessChanged { Change.State: SupervisorState.Running }
					when current == SessionStatus.Error => SessionStatus.Starting,
				AgentProcessChanged process => StatusForSupervisor(process.Change),
				_ => null,
			};

	/// <summary>
	/// Feeds whether the session's workflow run owes the agent its next turn or is deciding where to go. While it
	/// does, a session that would rest on Idle rests on Waiting: the run resumes it, so the user isn't needed yet.
	/// </summary>
	public void ObserveWorkflowHandOff(bool owed) => Apply(() => _workflowHandOff = owed);

	/// <summary>
	/// Feeds whether a workflow turn is being sent. Set before the run's turn is claimed, it holds the hand-off until
	/// the agent submits, drops or loses the turn; clear it when the claim or the send fails.
	/// </summary>
	public void ObserveWorkflowTurnSending(bool sending) => Apply(() => _workflowTurnSending = sending);

	/// <summary>
	/// Feeds whether the session has a live armed script, read under the machine's lock so racing script changes can't
	/// leave a stale answer. While one is, a session that would rest on Idle rests on Watching: a script can wake the
	/// agent, but it may run for days, so it never holds the update drain.
	/// </summary>
	public void ObserveScriptsLive(Func<bool> live) {
		ArgumentNullException.ThrowIfNull(live);
		Apply(() => _scriptsLive = live());
	}

	/// <summary>
	/// Feeds the user's keystrokes into the claude pane — wire to the claude terminal's input stream. No hook
	/// fires when a permission prompt is answered (the approved tool only reports back at PostToolUse, which for
	/// a long build is minutes later), but answering IS typing, so it resolves NeedsInput to Working. Anything
	/// ESC-prefixed except the bare Esc key never answers a dialog — arrows/mouse/focus reports, Alt chords, and
	/// the terminal's automatic OSC/DCS query replies — so only a lone 0x1b or a plain chunk counts. The hook
	/// stream corrects the guess within one event either way.
	/// </summary>
	public void ObserveUserInput(byte[] data) {
		ArgumentNullException.ThrowIfNull(data);
		if (data.Length == 0 || (data[0] == 0x1b && data.Length > 1)) {
			return;
		}

		Apply(() => {
			if (_primaryStatus == SessionStatus.NeedsInput) _primaryStatus = SessionStatus.Working;
		});
	}

	/// <summary>
	/// Maps a Notification to a status. A permission prompt becomes NeedsInput. The idle "waiting for your
	/// input" notice depends on where the session rests: from Working it means the turn ended without a Stop
	/// (the user interrupted), so it settles to Idle; from NeedsInput or Idle it changes nothing (it also fires
	/// right after Stop and while a prompt is open, and must not disturb those states).
	/// </summary>
	private static SessionStatus? ClassifyNotification(AgentNotification notification, SessionStatus current) {
		if (notification.Message is not { } message
			|| !message.Contains("waiting for your input", StringComparison.OrdinalIgnoreCase)) {
			return SessionStatus.NeedsInput;
		}

		return current is SessionStatus.Working or SessionStatus.Starting ? SessionStatus.Idle : null;
	}

	/// <summary>
	/// Feeds a supervisor transition for the session's Claude process — wire to
	/// <see cref="ProcessSupervisor.StateChanged"/>. A crash becomes Error; a post-crash restart becomes Starting.
	/// </summary>
	public void ObserveSupervisor(SupervisorStateChanged change) {
		var next = StatusForSupervisor(change);
		if (next is { } status) {
			Set(status);
		}
	}

	private static SessionStatus? StatusForSupervisor(SupervisorStateChanged change) =>
		change.State switch {
			SupervisorState.Failed => SessionStatus.Error,
			SupervisorState.BackingOff when change.ExitCode is not null => SessionStatus.Error,
			SupervisorState.Idle when change.ExitCode is not null => SessionStatus.Error,
			SupervisorState.Running when change.RestartCount > 0 => SessionStatus.Starting,
			_ => null,
		};

	private void Set(SessionStatus next) => Apply(() => _primaryStatus = next);

	private SessionStatus AggregateStatus() {
		var settled = SettledStatus();
		_restingOnHandOff = settled == SessionStatus.Idle && (_workflowHandOff || _workflowTurnSending);
		return _restingOnHandOff ? SessionStatus.Waiting
			: settled == SessionStatus.Idle && _scriptsLive ? SessionStatus.Watching
			: settled;
	}

	private SessionStatus SettledStatus() {
		if (_primaryStatus == SessionStatus.Error) return SessionStatus.Error;
		foreach (var candidate in new[] { SessionStatus.NeedsInput, SessionStatus.Working, SessionStatus.Waiting, SessionStatus.Starting }) {
			if (_primaryStatus == candidate || _conversationStatuses.ContainsValue(candidate)) return candidate;
			// Running background work will report back, so the session rests on Waiting, which holds the update drain.
			if (candidate == SessionStatus.Working && _backgroundRunning) return SessionStatus.Waiting;
		}
		return _primaryStatus;
	}

	// Runs the transition and the state swap under one lock, so a state-dependent rule (the idle notice) can't
	// race a concurrent event between reading the status and writing its result. Delivery is version-stamped:
	// when two transitions race (hook vs. supervisor vs. input threads), a notification that lost the race is
	// dropped instead of delivered after the newer one, so handlers never end on a stale status. A workflow
	// hand-off belongs to the turn that led to it, so one that ends idle reports the status that entered it.
	private void Apply(Action transition) {
		SessionStatus next;
		bool handOff;
		bool armedThisTurn;
		long version;
		lock (_gate) {
			transition();
			var candidate = AggregateStatus();
			if (candidate == _status) {
				return;
			}

			if (IsActive(candidate) && !IsActive(_status)) _scriptsLiveAtTurnStart = _scriptsLive;
			armedThisTurn = candidate == SessionStatus.Watching && !_scriptsLiveAtTurnStart;
			_status = candidate;
			next = candidate;
			handOff = _restingOnHandOff;
			version = ++_version;
		}

		lock (_deliveryGate) {
			if (version <= _deliveredVersion) {
				return;
			}

			_deliveredVersion = version;
			var origin = _handOffFrom ?? _delivered;
			bool rests = next is SessionStatus.Idle or SessionStatus.Watching;
			var change = new SessionStatusChange(rests ? origin : _delivered, next, armedThisTurn && _handOffFrom is null);
			_handOffFrom = handOff ? origin : null;
			_delivered = next;
			Changed?.Invoke(change);
		}
	}
}
