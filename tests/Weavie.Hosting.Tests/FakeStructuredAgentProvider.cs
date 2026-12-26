using System.Collections.Concurrent;
using Weavie.Core.Agents;

namespace Weavie.Hosting.Tests;

internal sealed class FakeStructuredAgentProvider : IAgentConsultProvider {
	// The provider owns its conversation the way a real agent owns its on-disk transcript: it outlives a worker
	// restart and is replayed on load. Keyed by worktree so each session replays only its own.
	private static readonly ConcurrentDictionary<string, List<AgentPaneMessage>> Transcripts =
		new(StringComparer.Ordinal);

	/// <summary>Drops every provider-owned transcript, modelling an agent that cannot replay.</summary>
	public static void ForgetTranscripts() => Transcripts.Clear();
	/// <summary>A prompt that makes the fake abandon its thread (emit a <c>transcript-reset</c>) instead of answering.</summary>
	public const string ResetPrompt = "reset-thread";

	/// <summary>A prompt that makes the fake emit one completed Markdown plan.</summary>
	public const string PlanPrompt = "emit-plan";
	public const string PlanRevisionPrompt = "revise-plan";
	/// <summary>A prompt that repeats the newest plan in a side conversation.</summary>
	public const string SidePlanPrompt = "emit-side-plan";
	public const string PlanRemovalPrompt = "remove-plan";
	public const string PlanReplayPrompt = "replay-plan";
	public const string PlanRemovedReplayPrompt = "replay-without-plan";
	public const string RevisedPlanMarkdown = "# Revised work plan\n\n## Implementation\n\nPreserve every paragraph.\n\n```text\nComplete source document\n```\n\n## Validation\n\nEnd of the revised plan.";

	public const string PlanMarkdown = "# Plan\n\n- Inspect the code\n- Implement the fix";

	/// <summary>A prompt prefix asking to review the plan file named after it.</summary>
	public const string PlanReviewPrompt = "review-plan:";

	/// <summary>A prompt that leaves one stoppable background task running.</summary>
	public const string BackgroundPrompt = "start-background";

	/// <summary>A prompt that leaves a turn the agent started on its own running.</summary>
	public const string AutonomousTurnPrompt = "start-autonomous-turn";

	public AgentProviderInfo Info { get; } = new() {
		Id = "structured",
		Name = "Fake structured agent",
		Capabilities = AgentProviderCapabilities.StructuredPane
			| AgentProviderCapabilities.CapabilityRegistry
			| AgentProviderCapabilities.Ide
			| AgentProviderCapabilities.Events,
		Available = true,
	};

	public string? ConversationId(string workspace) => null;

	public void SetConversation(string workspace, string? conversationId) => Transcripts.TryRemove(workspace, out _);

	public IReadOnlyList<AgentTranscriptEntry> ReadTranscript(string workspace) =>
		AgentTranscript.FromPaneJournal([.. Transcripts.GetOrAdd(workspace, static _ => []).Where(message => message.ConversationId is null)], []);

	public Action<AgentSessionContext> CreatingSession { get; set; } = _ => { };

	/// <summary>Every control change sessions took, in order: <c>apply</c> for a workflow's, <c>set</c> for the picker's.</summary>
	public ConcurrentQueue<string> ControlChanges { get; } = new();

	/// <summary>A model value whose apply the fake refuses, as an agent does a value it no longer advertises.</summary>
	public const string RefusedModel = "GPT Gone";

	/// <summary>Text that makes the fake refuse the turn carrying it, as an agent does a turn it cannot take.</summary>
	public const string RefusedTurn = "refuse this turn";

	/// <summary>What a probe reports; nothing by default, so any model in the catalog was harvested from a live session.</summary>
	public IReadOnlyList<AgentControlAxis> Probed { get; set; } = [];

	public Task<IReadOnlyList<AgentControlAxis>> ProbeControlsAsync(CancellationToken ct) => Task.FromResult(Probed);

	public Task<AgentConsultOutcome> ConsultAsync(AgentConsultRequest request, CancellationToken ct) =>
		throw new NotSupportedException();

	public Task<IHeadlessAgentConversation> OpenHeadlessAsync(AgentHeadlessOpening opening, CancellationToken ct) =>
		throw new NotSupportedException();

	public IAgentSession CreateSession(AgentSessionContext context) {
		ArgumentNullException.ThrowIfNull(context);
		CreatingSession(context);
		return new FakeStructuredAgentSession(
			context.Events,
			context.Output,
			Transcripts.GetOrAdd(context.Workspace, static _ => []),
			new FakeControls(ControlChanges, context.Controls));
	}

	// Emits a deterministic, persistable turn (a user echo + a completed agent message) so the transcript store
	// has real content to persist and replay. Keeps everything synchronous for race-free tests.
	// The fake's control log and the session-owned controls it reports restores and picks to, as an ACP conversation does.
	private sealed record FakeControls(ConcurrentQueue<string> Changes, IAgentSessionControls Session);

	private sealed class FakeStructuredAgentSession(IAgentEventSink events, ConversationOutput output, List<AgentPaneMessage> transcript, FakeControls controls)
		: IStructuredAgentSession, IStructuredAgentControls, IStructuredAgentBackgroundWork, IStructuredAgentWorkflowRail {
		private bool _started;
		private int _turns;

		public IReadOnlyList<AgentBackgroundItem> BackgroundWork { get; private set; } = [];

		public long CurrentTurn => _turns;

		public event Action<long?>? HistoryCut;

		public event Action<IReadOnlyList<AgentBackgroundItem>>? BackgroundWorkChanged;

		public Task<bool> StopBackgroundTaskAsync(string id) {
			BackgroundWork = [.. BackgroundWork.Select(item => item.Id == id ? item with { State = AgentBackgroundState.Stopped, CanStop = false } : item)];
			BackgroundWorkChanged?.Invoke(BackgroundWork);
			return Task.FromResult(true);
		}

		public event Action<AgentControlState>? ControlStateChanged;

		public event Action<IReadOnlyList<AgentTurnSubmission>>? QueuedSubmissionsChanged { add { } remove { } }

		public event Action<IReadOnlyList<AgentTurnSubmission>>? SubmissionsDropped { add { } remove { } }

		public IReadOnlyList<AgentTurnSubmission> QueuedSubmissions => [];

		public void RecordWorkflow(Weavie.Workflows.WorkflowRun run) =>
			AgentWorkflowRail.Record(output.View("structured", null), "structured", run, Emit);

		// Every replayable record the provider emits, so a reload can hand back the same conversation.
		private void Emit(AgentPaneMessage message) => output.Write(message, () => transcript.Add(message));

		public AgentControlState ControlState { get; private set; } = new() {
			Ready = true,
			Rewindable = false,
			Axes = [
				Axis("model", "Model", "GPT Test") with {
					Category = "model",
					Options = [
						new AgentControlOption { Id = "GPT Test", Label = "GPT Test" },
						new AgentControlOption { Id = "GPT Next", Label = "GPT Next" },
						new AgentControlOption { Id = RefusedModel, Label = RefusedModel },
					],
				},
				Axis("approvalPolicy", "Approvals", "On request"),
				Axis("sandbox", "Sandbox", "Workspace write") with {
					Options = [
						new AgentControlOption { Id = "Workspace write", Label = "Workspace write" },
						new AgentControlOption { Id = "Read only", Label = "Read only" },
					],
				},
			],
			Slash = [],
		};

		public void Restore() {
			_turns = transcript.Count(message => message.Type == "user-message");
			output.Restore([.. transcript], []);
		}

		public void Start() {
			if (_started) {
				return;
			}
			_started = true;
			events.Observe(new AgentSessionStarted("startup"));
			output.Write(new AgentPaneMessage { Type = "thread-ready", ProviderId = "structured", Status = "ready" }, static () => { });

			foreach (var (axis, value) in controls.Session.Restore().For(ControlState.Axes)) {
				ControlState = ControlState with { Axes = [.. ControlState.Axes.Select(a => a.Id == axis ? a with { Value = value, ValueLabel = value } : a)] };
			}
			controls.Session.Restored(ControlState.Axes, ControlState.Axes, []);
			ControlStateChanged?.Invoke(ControlState);
		}

		public void Submit(AgentTurnSubmission submission) {
			ArgumentNullException.ThrowIfNull(submission);
			if (!_started) {
				return;
			}

			if (submission.Text.Contains(RefusedTurn, StringComparison.Ordinal)) {
				throw new InvalidOperationException("The fake agent refuses this turn.");
			}

			if (submission.Text is BackgroundPrompt or AutonomousTurnPrompt) {
				bool turn = submission.Text == AutonomousTurnPrompt;
				BackgroundWork = [new AgentBackgroundItem {
					Id = "task:sleep", Kind = turn ? AgentBackgroundKind.Turn : AgentBackgroundKind.Task,
					Name = turn ? "Claude is working" : "sleep 30", Type = turn ? "turn" : "shell", Detail = null,
					LastActivity = null, Summary = null, OutputPath = null, Usage = null, State = AgentBackgroundState.Running, CanStop = true,
					StartedAtMs = 1, EndedAtMs = null, TranscriptItemId = null,
				}];
				BackgroundWorkChanged?.Invoke(BackgroundWork);
				return;
			}
			if (submission.Text == ResetPrompt) {
				transcript.Clear();
				output.Write(new AgentPaneMessage { Type = "transcript-reset", ProviderId = "structured" }, static () => { });
				return;
			}
			if (submission.Text == PlanPrompt) {
				_turns++;
				string turn = $"turn-{_turns}";
				string planItem = $"plan-{_turns}";
				Emit(new AgentPaneMessage {
					Type = "plan-delta",
					ProviderId = "structured",
					ThreadId = "thread-fake",
					TurnId = turn,
					ItemId = planItem,
					ItemType = "plan",
					Category = "plan",
					Text = "# Plan",
					Status = "inProgress",
				});
				Emit(new AgentPaneMessage {
					Type = "item-completed",
					ProviderId = "structured",
					ThreadId = "thread-fake",
					TurnId = turn,
					ItemId = planItem,
					ItemType = "plan",
					Category = "plan",
					Text = PlanMarkdown,
					Status = "completed",
				});
				return;
			}
			if (submission.Text == SidePlanPrompt) {
				Emit(transcript.Last(message => message.ItemType == "plan") with { ConversationId = "side" });
				return;
			}
			if (submission.Text is PlanRevisionPrompt or PlanRemovalPrompt) {
				var plan = transcript.Last(message => message.ItemType == "plan");
				Emit(plan with {
					Type = submission.Text == PlanRemovalPrompt ? "item-retracted" : "item-completed",
					Text = submission.Text == PlanRemovalPrompt ? null : RevisedPlanMarkdown,
				});
				return;
			}
			if (submission.Text.StartsWith(PlanReviewPrompt, StringComparison.Ordinal)) {
				_turns++;
				Emit(new AgentPaneMessage {
					Type = "approval-requested",
					ProviderId = "structured",
					ThreadId = "thread-fake",
					TurnId = $"turn-{_turns}",
					ItemId = $"request:review-{_turns}",
					RequestId = $"review-{_turns}",
					ItemType = "plan-review",
					PlanPath = submission.Text[PlanReviewPrompt.Length..],
					Actions = [
						new AgentActionOption { Id = "allow", Label = "Yes", Kind = "allow_once" },
						new AgentActionOption { Id = "reject", Label = "No", Kind = "reject_once" },
					],
					Status = "pending",
				});
				return;
			}
			if (submission.Text is PlanReplayPrompt or PlanRemovedReplayPrompt) {
				if (submission.Text == PlanRemovedReplayPrompt) transcript.RemoveAll(message => message.ItemType == "plan");
				output.Replace([.. transcript], []);
				return;
			}

			_turns++;
			string item = $"item-{_turns}";
			Emit(new AgentPaneMessage {
				Type = "user-message",
				ProviderId = "structured",
				ThreadId = "thread-fake",
				TurnId = $"turn-{_turns}",
				Text = submission.Text,
				Origin = submission.Origin.Recorded,
			});
			Emit(new AgentPaneMessage {
				Type = "item-completed",
				ProviderId = "structured",
				ThreadId = "thread-fake",
				TurnId = $"turn-{_turns}",
				ItemId = item,
				ItemType = "agentMessage",
				Text = $"echo: {submission.Text}" + (submission.Attachments.Count == 0 ? "" : $" [{submission.Attachments.Count} image(s)]"),
				Status = "completed",
			});
		}

		public void StartNewConversation() {
			transcript.Clear();
			_turns = 0;
			output.Write(new AgentPaneMessage { Type = "transcript-reset", ProviderId = "structured" }, static () => { });
			HistoryCut?.Invoke(null);
		}

		public void Notice(string text) => Emit(new AgentPaneMessage { Type = "notice", ProviderId = "structured", Text = text });

		public void Interrupt() {
		}

		// Restarting stops running work, as a real agent's process restart does.
		public void Restart() {
			BackgroundWork = [.. BackgroundWork.Select(item => item with { State = AgentBackgroundState.Stopped, CanStop = false })];
			BackgroundWorkChanged?.Invoke(BackgroundWork);
		}

		public void ResolvePermission(string requestId, string optionId) {
			var request = transcript.Last(message => message.RequestId == requestId);
			Emit(request with { Type = "approval-resolved", ItemType = null, PlanPath = null, Actions = null, Status = optionId });
		}

		public void ResolveInput(
			string requestId,
			string action,
			IReadOnlyDictionary<string, IReadOnlyList<string>> answers) {
		}

		public void Authenticate(
			string requestId,
			string methodId,
			IReadOnlyDictionary<string, IReadOnlyList<string>> answers) {
		}

		public void SetControl(string axis, string value) {
			controls.Changes.Enqueue($"set {axis}={value}");
			Take(axis, value);
			controls.Session.Picked(axis, ControlState.Axes, []);
		}

		public Task ApplyControlsAsync(IReadOnlyList<AgentControlValue> values) {
			// As an ACP conversation does, a value already in effect needs no request.
			foreach (var value in values.Where(v => ControlState.Axes.Any(a => a.Id == v.Axis && a.Value != v.Value))) {
				controls.Changes.Enqueue($"apply {value.Axis}={value.Value}");
				if (value.Value == RefusedModel) return Task.FromException(new AgentControlException($"{RefusedModel} is gone."));
				Take(value.Axis, value.Value);
			}

			return Task.CompletedTask;
		}

		private void Take(string axis, string value) {
			ControlState = ControlState with {
				Axes = [.. ControlState.Axes.Select(a => a.Id == axis ? a with { Value = value, ValueLabel = value } : a)],
			};
			ControlStateChanged?.Invoke(ControlState);
		}

		public ValueTask DisposeAsync() => ValueTask.CompletedTask;

		private static AgentControlAxis Axis(string id, string label, string valueLabel) => new() {
			Id = id,
			Label = label,
			Kind = "select",
			Value = valueLabel,
			ValueLabel = valueLabel,
			Options = [],
		};
	}
}
