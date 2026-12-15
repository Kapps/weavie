namespace Weavie.Core.Agents;

/// <summary>The lifecycle of one provider session rooted at one Weavie worktree.</summary>
public interface IAgentSession : IAsyncDisposable {
	/// <summary>The primary conversation's current turn number; 0 for a provider whose turns Weavie can't number.</summary>
	long CurrentTurn { get; }

	/// <summary>
	/// Raised after the primary history is cut: a rewind keeps only the turns before the given one; a clear passes null.
	/// </summary>
	event Action<long?> HistoryCut;
}

/// <summary>The terminal-facing lifecycle of one provider session rooted at one Weavie worktree.</summary>
public interface ITerminalAgentSession : IAgentSession {
	/// <summary>Builds the next child launch from the provider's current conversation state.</summary>
	AgentLaunch ResolveLaunch();

	/// <summary>
	/// Sets the opening turn a not-yet-launched session starts with, for the provider to carry into its launch.
	/// Consumed by the first <see cref="ResolveLaunch"/>, so a restart never replays it. Throws once the session
	/// has launched: the opening turn is part of starting the agent, not something typed at it afterwards.
	/// </summary>
	void SeedFirstTurn(AgentTurnSubmission turn);

	/// <summary>Observes raw output from the current PTY child.</summary>
	void ObserveTerminalOutput(ReadOnlyMemory<byte> data);

	/// <summary>Observes raw input written to the current PTY child.</summary>
	void ObserveTerminalInput(ReadOnlyMemory<byte> data);

	/// <summary>Observes an exit before the process supervisor applies restart policy.</summary>
	void ObserveProcessExit(AgentProcessExit exit);
}

/// <summary>A native structured agent session driven by host messages rather than terminal bytes.</summary>
public interface IStructuredAgentSession : IAgentSession {
	/// <summary>Restores the shared output ledger before the session is addressable.</summary>
	void Restore();

	/// <summary>Starts the structured runtime.</summary>
	void Start();

	/// <summary>Submits text and its exact staged attachments to the current provider thread.</summary>
	void Submit(AgentTurnSubmission submission);

	/// <summary>Adds a host line to the primary transcript.</summary>
	void Notice(string text);

	/// <summary>Interrupts the active turn.</summary>
	void Interrupt();

	/// <summary>Restarts the structured runtime process.</summary>
	void Restart();

	/// <summary>Abandons the current provider conversation and starts a fresh one.</summary>
	void StartNewConversation();

	/// <summary>Selects one exact provider-advertised permission option.</summary>
	void ResolvePermission(string requestId, string optionId);

	/// <summary>Resolves a provider request for structured user input.</summary>
	void ResolveInput(
		string requestId,
		string action,
		IReadOnlyDictionary<string, IReadOnlyList<string>> answers);

	/// <summary>Starts one exact provider-advertised authentication method.</summary>
	void Authenticate(
		string requestId,
		string methodId,
		IReadOnlyDictionary<string, IReadOnlyList<string>> answers);

	/// <summary>The accepted submissions still waiting for the provider, in delivery order.</summary>
	IReadOnlyList<AgentTurnSubmission> QueuedSubmissions { get; }

	/// <summary>Raised whenever the waiting submission set changes, with the authoritative queue.</summary>
	event Action<IReadOnlyList<AgentTurnSubmission>> QueuedSubmissionsChanged;

	/// <summary>Raised with the accepted submissions the session discarded before delivering them.</summary>
	event Action<IReadOnlyList<AgentTurnSubmission>> SubmissionsDropped;

}

/// <summary>A side conversation that can still be continued, with the question that started it.</summary>
public sealed record AgentAside(string Id, string Prompt, bool Running, string Label);

/// <summary>Side conversations owned by one structured agent session.</summary>
public interface IStructuredAgentSideConversations {
	/// <summary>The side conversations that can still be continued.</summary>
	IReadOnlyList<AgentAside> Asides { get; }

	/// <summary>Asks a question in a side conversation, optionally forking the primary history.</summary>
	void AskAside(bool fork, AgentTurnSubmission submission);

	/// <summary>Continues one exact side conversation without adding either message to the primary transcript.</summary>
	void ReplyAside(string conversationId, AgentTurnSubmission submission);

	/// <summary>Stops the turn nested conversation <paramref name="conversationId"/>, a side question or one a workflow owns, is working on; one not working is left alone.</summary>
	void StopAside(string conversationId);

	/// <summary>Runs an unpublished walkthrough request again in its original card.</summary>
	void RetryWalkthrough(string conversationId);
}

/// <summary>The rows a workflow run keeps in a structured agent session's own conversation.</summary>
public interface IStructuredAgentWorkflowRail {
	/// <summary>
	/// Records each of <paramref name="run"/>'s rows (see <see cref="AgentWorkflowRail"/>) that differs from the one the
	/// session's conversation already holds under its item id.
	/// </summary>
	void RecordWorkflow(Weavie.Workflows.WorkflowRun run);
}

/// <summary>The code a structured agent session's walkthroughs recorded.</summary>
public interface IStructuredAgentWalkthroughs {
	/// <summary>The copy <paramref name="hash"/> names, as walkthrough <paramref name="blockId"/> recorded it.</summary>
	string Source(string? conversationId, string blockId, string hash);
}

/// <summary>The cards of one structured agent session's transcript: side conversations, dashboards and the replies to
/// prompts asked from a selection.</summary>
public interface IStructuredAgentCards {
	/// <summary>Records whether <paramref name="card"/> is collapsed, so it stays that way across restarts.</summary>
	void SetCardCollapsed(AgentCardRef card, bool collapsed);

	/// <summary>Records the state of the reply card whose first prompt is <paramref name="submissionId"/>, so it stays
	/// that way across restarts.</summary>
	void SetReplyCard(string submissionId, AgentReplyCardState state);
}

/// <summary>What the user made of a reply card, which its surface draws under the selection it was asked about.</summary>
public enum AgentReplyCardState {
	/// <summary>Shown whole.</summary>
	Expanded,

	/// <summary>Shown as its heading.</summary>
	Collapsed,

	/// <summary>Not shown.</summary>
	Dismissed,
}

/// <summary>Rewinds one structured agent's primary conversation to just before an earlier prompt.</summary>
public interface IStructuredAgentRewind {
	/// <summary>Continues on a branch holding only the history before <paramref name="turnId"/>, prefilling its prompt.</summary>
	Task RewindBeforeAsync(string turnId);

	/// <summary>Rewinds to just before the latest primary prompt.</summary>
	Task RewindLatestAsync();
}

/// <summary>The historical evidence recorded by a conversation's finding events.</summary>
public interface IStructuredAgentFindings {
	/// <summary>Reads one immutable pin, scoped to this session and its conversation.</summary>
	AgentBlock FindingRevision(string? conversationId, string blockId, string revision);
}
