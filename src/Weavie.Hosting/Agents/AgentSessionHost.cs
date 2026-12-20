using Weavie.Core.Agents;
using Weavie.Core.Configuration;
using Weavie.Core.Sessions;
using Weavie.Hosting.Messaging;

namespace Weavie.Hosting.Agents;

/// <summary>Composes one provider session with Weavie's terminal or structured runtime host.</summary>
public sealed partial class AgentSessionHost : IAsyncDisposable {
	private readonly MessageFeatureChannel _messages;
	private readonly AgentPaneOutput _paneOutput;
	private readonly IAgentAuthenticationTerminal _authenticationTerminal;

	/// <summary>Creates the provider session and its pane runtime.</summary>
	public AgentSessionHost(
		IAgentProvider provider,
		Func<ConversationOutput, AgentSessionContext> contextFactory,
		MessageFeatureChannel messages,
		MessageFeatureChannel terminalMessages,
		SettingsStore settings,
		IPtyLauncher ptyLauncher) {
		ArgumentNullException.ThrowIfNull(provider);
		ArgumentNullException.ThrowIfNull(contextFactory);
		ArgumentNullException.ThrowIfNull(messages);
		ArgumentNullException.ThrowIfNull(terminalMessages);
		ArgumentNullException.ThrowIfNull(settings);
		ArgumentNullException.ThrowIfNull(ptyLauncher);
		_messages = messages;
		_paneOutput = new AgentPaneOutput(messages, settings.RequireInt(AgentSettings.PaneCoalesceMs), PublishPlans, Console.WriteLine);
		Output = new ConversationOutput(_paneOutput);
		var context = contextFactory(Output);
		_authenticationTerminal = context.AuthenticationTerminal;
		AuthenticationTerminal = context.AuthenticationTerminal as AgentAuthenticationTerminal;
		Provider = provider.Info;
		try {
			Session = provider.CreateSession(context);
		} catch {
			_authenticationTerminal.DisposeAsync().AsTask().GetAwaiter().GetResult();
			throw;
		}
		if (Session is ITerminalAgentSession terminalSession) {
			TerminalSession = terminalSession;
			Terminal = new TerminalController(
				terminalMessages,
				"agent",
				settings,
				ptyLauncher,
				new AgentTerminalProcess(terminalSession)) {
				Workspace = context.Workspace,
			};
		} else if (Session is IStructuredAgentSession structuredSession) {
			Structured = structuredSession;
			structuredSession.QueuedSubmissionsChanged += PublishQueuedSubmissions;
			structuredSession.SubmissionsDropped += PublishDroppedSubmissions;
			structuredSession.Restore();
		} else {
			throw new InvalidOperationException($"Provider '{Provider.Id}' returned an unsupported agent session.");
		}

		PushControls = ReplayControls;
		if (Session is IStructuredAgentControls controls) {
			Controls = controls;
			controls.ControlStateChanged += PublishControlState;
		}
		if (Session is IStructuredAgentUsage usage) {
			Usage = usage;
			usage.UsageChanged += PublishUsage;
		}
		if (Session is IStructuredAgentBackgroundWork background) {
			Background = background;
			background.BackgroundWorkChanged += PublishBackground;
		}
		SideConversations = Session as IStructuredAgentSideConversations;
		Cards = Session as IStructuredAgentCards;
		WorkflowRail = Session as IStructuredAgentWorkflowRail;
		Findings = Session as IStructuredAgentFindings;
		Walkthroughs = Session as IStructuredAgentWalkthroughs;
		Rewind = Session as IStructuredAgentRewind;
	}

	/// <summary>The shared conversation ledger.</summary>
	public ConversationOutput Output { get; }

	/// <summary>The selected provider identity.</summary>
	public AgentProviderInfo Provider { get; }

	/// <summary>The live provider session.</summary>
	public IAgentSession Session { get; }

	/// <summary>The provider's compatibility terminal pane, when terminal-backed.</summary>
	public TerminalController? Terminal { get; }

	/// <summary>The provider's terminal-facing session, when terminal-backed.</summary>
	public ITerminalAgentSession? TerminalSession { get; }

	/// <summary>The provider's structured runtime, when native-pane backed.</summary>
	public IStructuredAgentSession? Structured { get; }

	/// <summary>The session's role and edits for a control state, which the session owns and every controls push carries.</summary>
	internal Func<AgentControlState, AgentRolesWire> Roles { get; set; } = _ => AgentRolesWire.None;

	/// <summary>Pushes the current controls after a change; the session runs it apart from the agent's own locks.</summary>
	internal Action PushControls { get; set; }

	/// <summary>The provider's live model/approvals/sandbox controls, when it exposes them.</summary>
	public IStructuredAgentControls? Controls { get; }

	/// <summary>The provider's live context-window and usage-limit reporting, when it exposes it.</summary>
	public IStructuredAgentUsage? Usage { get; }

	/// <summary>The subagents and background tasks the structured agent runs, when it reports them.</summary>
	public IStructuredAgentBackgroundWork? Background { get; }

	/// <summary>The context-preserving side-conversation surface, when the structured agent supports it.</summary>
	public IStructuredAgentSideConversations? SideConversations { get; }

	/// <summary>The transcript's collapsible cards, when the structured agent has them.</summary>
	public IStructuredAgentCards? Cards { get; }

	/// <summary>Where a workflow run keeps its rows, or <see langword="null"/> for an agent with no conversation of Weavie's.</summary>
	public IStructuredAgentWorkflowRail? WorkflowRail { get; }

	/// <summary>The code its walkthroughs recorded, when the structured agent can publish them.</summary>
	public IStructuredAgentWalkthroughs? Walkthroughs { get; }

	/// <summary>Reads this session's saved findings.</summary>
	public IStructuredAgentFindings? Findings { get; }

	/// <summary>The conversation-rewind surface, when the structured agent supports it.</summary>
	public IStructuredAgentRewind? Rewind { get; }

	internal AgentAuthenticationTerminal? AuthenticationTerminal { get; }

	/// <inheritdoc/>
	public async ValueTask DisposeAsync() {
		Terminal?.Dispose();
		try {
			await DisposeProviderAsync().ConfigureAwait(false);
		} finally {
			await _authenticationTerminal.DisposeAsync().ConfigureAwait(false);
		}
		if (Structured is { } structured) {
			structured.QueuedSubmissionsChanged -= PublishQueuedSubmissions;
			structured.SubmissionsDropped -= PublishDroppedSubmissions;
		}
		if (Controls is { } controls) {
			controls.ControlStateChanged -= PublishControlState;
		}
		if (Usage is { } usage) {
			usage.UsageChanged -= PublishUsage;
		}
		if (Background is { } background) {
			background.BackgroundWorkChanged -= PublishBackground;
		}
		await _paneOutput.DisposeAsync().ConfigureAwait(false);
	}

	/// <summary>Replays every structured-agent surface owned by this session.</summary>
	public void ReplayState() => ReplayState(_messages);

	internal void ReplayState(MessageTargetFeature messages) =>
		ReplayState((IMessageFeatureTarget)messages);

	internal Task DrainPaneAsync(CancellationToken ct) => _paneOutput.DrainAsync(ct);

	private void ReplayState(IMessageFeatureTarget messages) {
		if (AuthenticationTerminal is { } authenticationTerminal) {
			messages.Publish("authenticationTerminal", WireJson.Default.AuthenticationTerminalState, new(authenticationTerminal.Active));
		}
		if (Structured is null) {
			return;
		}

		ReplayControls(messages);
		ReplayUsage(messages);
		if (Background is not null) messages.Publish("background", WireJson.Default.AgentBackgroundMessage, AgentBackgroundProtocol.Message(Background.BackgroundWork));
		messages.Publish("queue", WireJson.Default.AgentQueueMessage, AgentQueueProtocol.Message(Structured.QueuedSubmissions));
	}

	/// <summary>Replays the current control state, so a (re)connecting web view shows the live model/approvals/sandbox.</summary>
	public void ReplayControls() => ReplayControls(_messages);

	private void ReplayControls(IMessageFeatureTarget messages) {
		if (Controls is not null) {
			messages.Publish("controls", WireJson.Default.AgentControlsMessage, AgentControlsProtocol.Message(Controls.ControlState, Roles(Controls.ControlState)));
		}
	}

	private void ReplayUsage(IMessageFeatureTarget messages) {
		if (Usage is not null) {
			messages.Publish("usage", WireJson.Default.AgentUsageMessage, AgentUsageProtocol.Message(Usage.Snapshot));
		}
	}

	/// <summary>Disposes provider integration after the terminal has already stopped.</summary>
	public ValueTask DisposeProviderAsync() => Session.DisposeAsync();

	// The push also reads what the session owns, so its owner decides when it runs; it always reads the state anew.
	private void PublishControlState(AgentControlState state) => PushControls();

	private void PublishQueuedSubmissions(IReadOnlyList<AgentTurnSubmission> queued) =>
		_messages.Publish("queue", WireJson.Default.AgentQueueMessage, AgentQueueProtocol.Message(queued));

	private void PublishDroppedSubmissions(IReadOnlyList<AgentTurnSubmission> dropped) {
		foreach (var submission in dropped) {
			_messages.Publish("submissionState", WireJson.Default.SubmissionState, SubmissionState.Dropped(submission.Id));
		}
	}

	private void PublishUsage(AgentUsageSnapshot usage) =>
		_messages.Publish("usage", WireJson.Default.AgentUsageMessage, AgentUsageProtocol.Message(usage));

	private void PublishBackground(IReadOnlyList<AgentBackgroundItem> items) =>
		_messages.Publish("background", WireJson.Default.AgentBackgroundMessage, AgentBackgroundProtocol.Message(items));

	private sealed class AgentTerminalProcess(ITerminalAgentSession session) : ITerminalProcess {
		public AgentLaunch ResolveLaunch() => session.ResolveLaunch();

		public void ObserveTerminalOutput(ReadOnlyMemory<byte> data) => session.ObserveTerminalOutput(data);

		public void ObserveTerminalInput(ReadOnlyMemory<byte> data) => session.ObserveTerminalInput(data);

		public void ObserveProcessExit(AgentProcessExit exit) => session.ObserveProcessExit(exit);
	}
}
