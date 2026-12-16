using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Weavie.Core.Agents;
using Weavie.Core.Inference;
using Weavie.Core.Sessions;
using static Weavie.AgentClientProtocol.AcpJson;

namespace Weavie.AgentClientProtocol;

internal sealed partial class AcpConversation {
	private Core.Usage.ModelDispatch _turnUsage = Core.Usage.ModelDispatch.Workspace;
	private readonly AcpPrompt _usagePrompt = new();

	private async Task DeliverPromptAsync(string threadId, AgentTurnSubmission submission) {
		bool guidanceSentBefore = false;
		JsonElement result = default;
		Exception? failure = null;
		bool emitted = false;
		try {
			Task<AcpPromptResult>? request = null;
			lock (_turnTransitionGate) {
				if (Live) {
					lock (_gate) guidanceSentBefore = _guidanceSent;
					var prompt = BuildPrompt(submission);
					try {
						SaveContinuation();
					} catch (AcpSessionStoreException ex) {
						_endpoint.Value.Terminate(ex.Message);
						throw;
					}
					CompleteReply();
					Emit(new AgentPaneMessage {
						Type = "turn-started",
						ProviderId = Definition.Id,
						ThreadId = threadId,
						TurnId = TurnId(),
						IsPrimaryThread = !_spec.Side,
						StartedAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
					});
					foreach (var row in SubmissionRows(
						submission,
						submission.Kind == AgentTurnSubmissionKind.ProviderCommand ? "user-command" : "user-message",
						prompt.Images)) Emit(row);
					emitted = true;
					Observe(new AgentPromptSubmitted(threadId, submission.Text));
					Background.ClearFinished();
					_turnUsage = _binding.Tools.BeginTurn(submission, Independent || submission.Kind == AgentTurnSubmissionKind.Prompt || submission.CarriesTurnContext);
					string? model = InferenceControlAxes.Model(Snapshot.Axes)?.Value;
					bool fresh = TurnNumber == 1 && _spec.Opening is not ForkFromOpening && _spec.Seed.Continuation.SessionId is null;
					request = _usagePrompt.SendAsync(_endpoint.Value, prompt.Blocks, _turnUsage,
						new(Definition.Id, model), fresh, CancellationToken.None);
				}
			}
			if (request is not null) result = (await request.ConfigureAwait(false)).Response;
		} catch (Exception error) {
			failure = error;
		}
		// Completion publication and release of the delivery slot are one transition.
		lock (_turnTransitionGate) {
			try {
				// It left the queue and never reached the transcript.
				if (!emitted) _port.SubmissionsDropped([submission]);
				if (!Live) return;
				if (failure is not null) ExceptionDispatchInfo.Throw(failure);
				string stopReason = RequiredString(result, "stopReason", "session/prompt response");
				string turnId = TurnId();
				bool background;
				lock (_gate) {
					_promptActive = false;
					if (_cancelRequested) _cancelRequested = false;
					background = HasBackgroundWorkLocked();
					_waitingForBackground = background;
				}
				CompletePermissionTools(turnId);
				Observe(new AgentTurnStopped(WillResume: background));
				CompleteReply();
				NoticeUnclaimedBlocks();
				if (stopReason == "refusal") RetractTurn(turnId);
				else ForgetTurnItems(turnId);
				Emit(new AgentPaneMessage {
					Type = "turn-completed",
					ProviderId = Definition.Id,
					ThreadId = threadId,
					TurnId = turnId,
					Status = stopReason,
				});
				if (!background) SignalSettled();
			} catch (Exception ex) when (ex is not OperationCanceledException) {
				if (!Live) return;
				bool cancellationFailed;
				lock (_gate) cancellationFailed = _cancelRequested && ex is not AcpRequestException { Code: -32800 };
				if (cancellationFailed) {
					FailRuntimeSerialized(new AcpProtocolException($"{Definition.Name} could not cancel the turn: {ex.Message}"));
				} else if (ex is AcpRequestException { Code: -32000 } authenticationRequired) {
					TerminalizedTool[] tools;
					string turnId = TurnId();
					lock (_gate) {
						tools = TerminalizeActiveToolsLocked("failed");
						_promptActive = false;
						_waitingForBackground = false;
						_guidanceSent = guidanceSentBefore;
						_pendingSubmissions.Requeue(submission);
					}
					ObserveTerminalizedTools(tools);
					Observe(new AgentTurnStopped(WillResume: false));
					CompleteReply();
					NoticeUnclaimedBlocks();
					PublishTerminalizedToolMessages(tools);
					RetractTurn(turnId);
					Emit(new AgentPaneMessage {
						Type = "turn-completed",
						ProviderId = Definition.Id,
						ThreadId = threadId,
						TurnId = turnId,
						Status = "authentication_required",
					});
					RequestAuthentication(authenticationRequired.Message, opensSession: false);
				} else if (ex is IOException or AcpProtocolException) {
					FailRuntimeSerialized(ex);
				} else {
					bool cancelled = ex is AcpRequestException { Code: -32800 };
					TerminalizedTool[] tools;
					bool background;
					lock (_gate) {
						tools = TerminalizeActiveToolsLocked(cancelled ? "cancelled" : "failed");
						_promptActive = false;
						if (_cancelRequested) _cancelRequested = false;
						background = HasBackgroundWorkLocked();
						_waitingForBackground = background;
					}
					ObserveTerminalizedTools(tools);
					Observe(new AgentTurnStopped(WillResume: background));
					CompleteReply();
					NoticeUnclaimedBlocks();
					PublishTerminalizedToolMessages(tools);
					Emit(new AgentPaneMessage {
						Type = "turn-completed",
						ProviderId = Definition.Id,
						ThreadId = threadId,
						TurnId = TurnId(),
						Status = cancelled ? "cancelled" : "failed",
						Summary = ex.Message,
					});
					if (!cancelled) EmitFailure(ex);
					if (!background) SignalSettled();
				}
			} finally {
				lock (_gate) _promptDeliveryActive = false;
				if (Live) DispatchPendingSubmission();
				ReleaseIdleWaiters();
			}
		}
	}
}
