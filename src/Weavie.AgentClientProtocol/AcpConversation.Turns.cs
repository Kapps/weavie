using System.Text.Json;
using System.Text.Json.Nodes;
using Weavie.Core.Agents;
using Weavie.Core.Mcp;
using Weavie.Core.Sessions;
using static Weavie.AgentClientProtocol.AcpJson;

namespace Weavie.AgentClientProtocol;

internal sealed partial class AcpConversation {
	internal bool Rewinding {
		get { lock (_gate) return _rewinding; }
		set { lock (_gate) _rewinding = value; }
	}

	/// <summary>Returns the canonical submission, or null when it carries nothing to send.</summary>
	internal AgentTurnSubmission? Normalize(AgentTurnSubmission submission) {
		lock (_gate) {
			submission = NormalizeSubmissionLocked(submission);
			return submission.Text.Length == 0 && submission.Attachments.Count == 0 ? null : submission;
		}
	}

	internal void Enqueue(AgentTurnSubmission submission) {
		lock (_gate) _pendingSubmissions.Enqueue(submission);
	}

	internal void Submit(AgentTurnSubmission submission) {
		if (!OwnsWork) throw new InvalidOperationException("A subagent takes no prompts.");
		if (Normalize(submission) is not { } normalized) return;
		Enqueue(normalized);
		DispatchPendingSubmission();
	}

	private void FlushPendingSubmissions() => DispatchPendingSubmission();

	internal void DispatchPendingSubmission() {
		try {
			lock (_turnTransitionGate) DeliverNextSubmission();
		} finally {
			PublishQueue();
		}
	}

	private void DeliverNextSubmission() {
		AgentTurnSubmission? submission;
		string? threadId;
		bool steer = false;
		lock (_gate) {
			if (!_ready || _rewinding || _authenticationPending || _cancelRequested || _pendingSubmissions.Count == 0
				|| (_steering || _promptDeliveryActive) && !_promptActive) {
				return;
			}
			threadId = _sessionId ?? throw new InvalidOperationException("The ACP session is not ready.");
			if (_promptActive) {
				if (!_features.Steering || _steering || _steeringRefused) return;
				// A provider command owns its own turn, so it waits here without holding back what steers past it.
				submission = _pendingSubmissions.TakeFirst(pending => pending.Kind == AgentTurnSubmissionKind.Prompt);
				if (submission is null) return;
				steer = true;
				_steering = true;
				_steer = submission;
			} else {
				submission = _pendingSubmissions.Dequeue();
				_promptActive = true;
				_steeringRefused = false;
				_promptDeliveryActive = true;
				_waitingForBackground = false;
				_turnNumber++;
			}
		}
		if (!steer && TurnId() == "1") RaiseControls(); // The first prompt makes the conversation rewindable.
		var delivery = steer
			? DeliverSteeringAsync(submission)
			: DeliverPromptAsync(threadId, submission);
		Run(() => delivery);
	}

	// Serialized so concurrent publishers cannot deliver an older queue after a newer one and leave the
	// composer showing work that is already on its way to the provider.
	private void PublishQueue() {
		lock (_turnTransitionGate) {
			AgentTurnSubmission[]? waiting = null;
			lock (_gate) {
				if (_pendingSubmissions.Version != _publishedQueueVersion) {
					_publishedQueueVersion = _pendingSubmissions.Version;
					waiting = _pendingSubmissions.Snapshot();
				}
			}
			if (waiting is not null) _port.QueueChanged(waiting);
		}
	}

	private async Task DeliverSteeringAsync(AgentTurnSubmission submission) {
		bool retryAsPrompt = false;
		try {
			Task<JsonElement> request;
			AgentPaneMessage[] rows;
			lock (_turnTransitionGate) {
				if (!Live) return;
				var prompt = BuildPrompt(submission);
				CompleteContentStreams();
				rows = [.. SubmissionRows(submission, "user-steer", prompt.Images)];
				// Reserve the journal positions before the agent can reply. Only injection publishes the input.
				foreach (var row in rows) Emit(new AgentPaneMessage {
					Type = "steer-position",
					ProviderId = row.ProviderId,
					ThreadId = row.ThreadId,
					TurnId = row.TurnId,
					ItemId = row.ItemId,
				});
				request = _endpoint.Value.RequestAsync(
					"_session/steering",
					new JsonObject {
						["prompt"] = prompt.Blocks,
						["_meta"] = new JsonObject {
							["steering"] = new JsonObject { ["idleBehavior"] = "promptRequired" },
						},
					},
					CancellationToken.None);
			}
			var result = await request.ConfigureAwait(false);
			lock (_turnTransitionGate) {
				if (!Live) return;
				switch (RequiredString(result, "outcome", "_session/steering response")) {
					case "injected":
						foreach (var row in rows) Emit(row);
						lock (_gate) _steer = null;
						break;
					case "promptRequired":
						lock (_gate) {
							_pendingSubmissions.Requeue(submission);
							_steer = null;
						}
						retryAsPrompt = true;
						break;
					case "failed":
						RefuseSteering(submission);
						break;
					case "startedNewTurn":
						throw new AcpProtocolException(
							$"{Definition.Name} started an untracked turn instead of returning promptRequired.");
					default:
						throw new AcpProtocolException("The ACP steering response has an unknown outcome.");
				}
			}
		} catch (AcpRequestException ex) {
			lock (_turnTransitionGate) {
				if (!Live) return;
				_log($"[acp:{Definition.Id}] {ex.Message}");
				RefuseSteering(submission);
			}
		} catch (Exception ex) when (ex is not OperationCanceledException) {
			lock (_turnTransitionGate) {
				if (!Live) return;
				if (ex is IOException or AcpProtocolException) FailRuntimeSerialized(ex);
				else EmitFailure(ex);
			}
		} finally {
			bool dispatch;
			bool lost;
			lock (_gate) {
				// Settling it or ending the conversation released the steer; one still held went nowhere.
				lost = ReferenceEquals(_steer, submission);
				if (lost) _steer = null;
				if (Live) _steering = false;
				dispatch = Live && (!retryAsPrompt || !_promptActive);
			}
			if (lost) _port.SubmissionsDropped([submission]);
			if (dispatch) DispatchPendingSubmission();
			else PublishQueue();
			ReleaseIdleWaiters();
		}
	}

	/// <summary>Completes when no turn is running, being delivered, or queued, or when the conversation ends.</summary>
	internal Task WhenIdleAsync(CancellationToken ct) {
		TaskCompletionSource idle;
		lock (_gate) {
			if (IdleLocked) return Task.CompletedTask;
			idle = new(TaskCreationOptions.RunContinuationsAsynchronously);
			_idleWaiters.Add(idle);
		}
		return Task.WhenAny(idle.Task, _completion.Task).WaitAsync(ct);
	}

	private readonly List<TaskCompletionSource> _idleWaiters = [];

	private bool IdleLocked => !_promptActive && !_promptDeliveryActive && !_steering && _pendingSubmissions.Count == 0;

	private void ReleaseIdleWaiters() {
		TaskCompletionSource[] released;
		lock (_gate) {
			if (!IdleLocked || _idleWaiters.Count == 0) return;
			released = [.. _idleWaiters];
			_idleWaiters.Clear();
		}
		foreach (var waiter in released) waiter.TrySetResult();
	}


	// A turn that takes no steer, such as Codex's /compact: the submission leads the queue for its own
	// turn and nothing else steers into this one.
	private void RefuseSteering(AgentTurnSubmission submission) {
		lock (_gate) {
			_pendingSubmissions.Requeue(submission);
			_steer = null;
			_steeringRefused = true;
		}
	}

	private AgentTurnSubmission NormalizeSubmissionLocked(AgentTurnSubmission submission) {
		// Refused here, before the turn is accepted, whenever the agent's features are already known.
		if (_ready) RequireImageSupport(submission);
		if (submission.Kind == AgentTurnSubmissionKind.Prompt) {
			if (submission.CommandName.Length != 0) {
				throw new InvalidOperationException("An ordinary prompt cannot name a provider command.");
			}
			return submission;
		}
		if (submission.Kind == AgentTurnSubmissionKind.McpPrompt) {
			var prompt = McpPromptCatalog.Require(submission.CommandName);
			return submission with { Text = CanonicalCommandText(submission.Text, prompt.Name) };
		}
		if (submission.Kind != AgentTurnSubmissionKind.ProviderCommand) {
			throw new InvalidOperationException($"Unknown agent submission kind '{submission.Kind}'.");
		}
		if (submission.CommandName.Length == 0) throw new InvalidOperationException("A provider command must include its name.");
		if (_ready) ResolveProviderCommandLocked(submission.CommandName);
		return submission with { Text = CanonicalCommandText(submission.Text, submission.CommandName) };
	}

	private AgentSlashEntry ResolveProviderCommandLocked(string name) {
		if (name.Length == 0) throw new InvalidOperationException("A provider command must include its name.");
		return _commands.FirstOrDefault(command => string.Equals(command.Name, name, StringComparison.Ordinal))
			?? throw new InvalidOperationException(
				$"{Definition.Name} no longer advertises the '/{name}' command.");
	}

	private static string CanonicalCommandText(string text, string name) {
		string prefix = "/" + name;
		if (!text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
			|| text.Length > prefix.Length && !char.IsWhiteSpace(text[prefix.Length])) {
			throw new InvalidOperationException($"The slash command text does not invoke '/{name}'.");
		}
		return prefix + text[prefix.Length..];
	}

	private void RetractTurn(string turnId) {
		string[] itemIds;
		lock (_gate) {
			itemIds = _turnItemIds.Remove(turnId, out var items) ? [.. items] : [];
		}
		foreach (string itemId in itemIds) Emit(Retraction(turnId, itemId));
	}

	private AgentPaneMessage Retraction(string turnId, string itemId) => new() {
		Type = "item-retracted",
		ProviderId = Definition.Id,
		ThreadId = SessionId(),
		TurnId = turnId,
		ItemId = itemId,
		Status = "retracted",
	};

	private void ForgetTurnItems(string turnId) {
		lock (_gate) _turnItemIds.Remove(turnId);
	}

	// Started synchronously so it reaches the agent ahead of anything sent after it, such as session/close.
	private void CancelPrompt() {
		var cancellation = _endpoint.Value.CancelAsync();
		RunRuntime(() => cancellation);
	}

	// A side conversation stopped while it opens never sends its prompt; it opens idle, its turn stopped.
	private void StopUnsentTurn(AgentTurnSubmission[] unsent) {
		_port.SubmissionsDropped(unsent);
		Emit(new AgentPaneMessage {
			Type = "turn-completed",
			ProviderId = Definition.Id,
			ThreadId = SessionId(),
			TurnId = TurnId(),
			Status = "cancelled",
		});
	}

	internal void Interrupt() {
		lock (_turnTransitionGate) {
			string? sessionId;
			TerminalizedTool[] cancelled = [];
			AgentTurnSubmission[] unsent = [];
			lock (_gate) {
				if (_spec.Side && !_ready) unsent = _pendingSubmissions.Clear();
				_cancelRequested = _promptActive || HasBackgroundWorkLocked();
				sessionId = _ready ? SessionId() : null;
				// ACP: the client marks the cancelled turn's unfinished tool calls cancelled; agents may never report them.
				if (sessionId is not null && _promptActive) {
					string turnId = TurnId();
					cancelled = TerminalizeToolsLocked("cancelled", tool => tool.TurnId == turnId && !tool.Backgrounded);
				}
			}
			if (sessionId is not null) CancelPrompt();
			if (unsent.Length > 0) StopUnsentTurn(unsent);
			ObserveTerminalizedTools(cancelled);
			PublishTerminalizedToolMessages(cancelled);
			PublishQueue();
			bool interactionCancelled = CancelPendingInteractions();
			if (interactionCancelled && sessionId is null && _spec.Side) {
				lock (_gate) if (_sessionOpening) return;
				Terminate(new InvalidOperationException("Side conversation interrupted."));
				return;
			}
			if (interactionCancelled && sessionId is null) {
				Observe(new AgentTurnStopped(WillResume: false));
			}
			if (interactionCancelled) {
				bool settled;
				lock (_gate) {
					settled = _spec.Side
						&& _ready
						&& !_promptActive
						&& !HasBackgroundWorkLocked()
						&& _pendingSubmissions.Count == 0;
				}
				if (settled) SignalSettled();
			}
		}
	}
}
