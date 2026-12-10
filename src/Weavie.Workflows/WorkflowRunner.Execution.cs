using System.Text.Json;

namespace Weavie.Workflows;

public sealed partial class WorkflowRunner {
	private WorkflowStageExecution? _execution;

	/// <summary>The exact current stage visit, including a paused visit, or null once the run ends.</summary>
	public WorkflowStageExecution? Execution {
		get { lock (_gate) return _execution; }
	}

	/// <summary>Captures the current visit and round for one tool admission; a continuation stage takes none.</summary>
	public WorkflowStageCall? CaptureStageCall() {
		lock (_gate) return _execution is { Conversation: null } && _definition!.Stage(_run!.Stage).Continuation is null ? _execution.Capture() : null;
	}

	internal WorkflowStageCall Capture(WorkflowStageExecution execution) {
		lock (_gate) return new(this, execution, execution.Round);
	}

	internal string StageBlock(WorkflowStageExecution execution, bool continues) {
		lock (_gate) return ReferenceEquals(_execution, execution)
			? WorkflowStageBlock.Compose(_run, _definition, _environment.Words, ownsStage: true, continues ? execution.Conversation?.Opener : null)
			: "";
	}

	internal string CompleteStage(WorkflowStageCall call, JsonElement outputs, string summary) {
		lock (_gate) {
			Validate(call);
			return CompleteStageLocked(outputs, summary);
		}
	}

	internal void FailStage(WorkflowStageCall call, string reason) {
		lock (_gate) {
			Validate(call);
			Apply(Transitions().Fail(Live(), reason));
		}
	}

	internal void ConversationEnded(WorkflowStageExecution execution, string reason) {
		lock (_gate) {
			if (_closed || !ReferenceEquals(_execution, execution) || _run is not { IsFinished: false } run || run.Phase == WorkflowPhase.Paused) return;
			Apply(Transitions().ConversationEnded(run, reason));
		}
	}

	// A turn nobody can answer ended with the stage still open, so nothing would ever move the run on.
	internal void TurnEnded(WorkflowStageExecution execution, string reply) {
		lock (_gate) {
			if (_closed || !ReferenceEquals(_execution, execution) || _run is not { Phase: WorkflowPhase.Open, Kickoff: null } run) return;
			Apply(Transitions().Fail(run, reply.Length > 0
				? $"its agent ended the turn without completing or failing the stage, saying: {reply}"
				: "its agent ended the turn without completing or failing the stage."));
		}
	}

	private void Validate(WorkflowStageCall call) {
		if (!ReferenceEquals(call.Execution, _execution) || call.Round != _execution.Round) {
			throw new WorkflowException("This tool call belongs to a stage execution or completion round that has ended.");
		}
	}

	// A stage with work borrows its turn's conversation; a stage with stages, or a repetition whose entries are done, takes no turn.
	private WorkflowStageExecution CreateExecution() {
		var run = _run!;
		var stage = _definition!.Stage(run.Stage);
		var live = WorkflowTransitions.Live(run);
		bool turns = stage.Run is not null && (!stage.Repeats || live.IsEntryOf(stage.Id));
		return new(this, run.Id, WorkflowTransitions.Leaf(run, stage.Id), stage,
			turns && WorkflowTransitions.TurnConversation(run, _definition) is { } key ? Describe(run, key) : null);
	}

	/// <summary>What the host needs to keep stage conversation <paramref name="key"/> of the live run.</summary>
	public WorkflowStageConversation Conversation(WorkflowConversationRef key) {
		lock (_gate) return Describe(_run ?? throw new WorkflowException("This session has no workflow run."), key);
	}

	/// <summary>Whether conversation <paramref name="key"/> of the live run is in use for this pass of its record.</summary>
	public bool HasOpened(WorkflowConversationRef key) {
		ArgumentNullException.ThrowIfNull(key);
		lock (_gate) return _run?.FrameOf(key.Frame)?.Opened.Contains(key.Opener) == true;
	}

	/// <summary>
	/// Records conversation <paramref name="key"/>, opened to be forked before it took a turn of its own, as in use for
	/// this pass, so the stages that run in it continue it; nothing changes once its record is gone.
	/// </summary>
	public void MarkOpened(WorkflowConversationRef key) {
		ArgumentNullException.ThrowIfNull(key);
		lock (_gate) {
			if (!_closed && _run is { IsFinished: false } run && run.FrameOf(key.Frame) is not null) Commit(WorkflowTransitions.Opened(run, key), []);
		}
	}

	/// <summary>The agent's own id kept for conversation <paramref name="key"/> of the live run, or <see langword="null"/>.</summary>
	public string? ConversationSession(WorkflowConversationRef key) {
		ArgumentNullException.ThrowIfNull(key);
		lock (_gate) return _run?.FrameOf(key.Frame)?.Sessions.GetValueOrDefault(key.Opener);
	}

	/// <summary>Keeps <paramref name="sessionId"/> as conversation <paramref name="key"/>'s; nothing changes once its record is gone.</summary>
	public void KeepConversationSession(WorkflowConversationRef key, string sessionId) {
		ArgumentNullException.ThrowIfNull(key);
		lock (_gate) {
			if (!_closed && _run is { IsFinished: false } run && run.FrameOf(key.Frame) is not null) {
				Commit(WorkflowTransitions.Update(run, key.Frame, frame => frame with { Sessions = new(frame.Sessions) { [key.Opener] = sessionId } }), []);
			}
		}
	}

	private WorkflowStageConversation Describe(WorkflowRun run, WorkflowConversationRef key) {
		var definition = _definition ?? throw new WorkflowException("This run's definition is unavailable; cancel it.");
		var opener = definition.Stage(key.Opener);
		return new WorkflowStageConversation {
			Key = key,
			Opener = opener,
			Source = opener.Context == WorkflowContext.Fork ? WorkflowTransitions.Source(run, key) : null,
			Agent = AgentOf(definition, run, opener),
			Title = run.Place(key.Frame, opener.Id, totals: false),
		};
	}

	private void UpdateExecution(IReadOnlyList<WorkflowEffect> effects, bool completed) {
		if (_run!.IsFinished || effects.Any(effect => effect is WorkflowEffect.EnterStage)) {
			_execution?.Retire(completed);
			_execution = _run.IsFinished ? null : CreateExecution();
		} else if (effects.Any(effect => effect is WorkflowEffect.ReviseStage)) {
			_execution!.Round++;
		}
	}
}
