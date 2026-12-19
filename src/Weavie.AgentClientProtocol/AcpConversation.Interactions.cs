using System.Text.Json.Nodes;
using Weavie.Core.Agents;
using static Weavie.AgentClientProtocol.AcpJson;

namespace Weavie.AgentClientProtocol;

internal sealed partial class AcpConversation {
	internal void ResolvePermission(string requestId, string optionId) {
		if (!_pendingRequests.TryGetValue(requestId, out var pending) || pending.Kind != "permission") {
			EmitStaleInteraction(requestId, "permission");
			return;
		}
		var option = pending.Data.EnumerateArray().FirstOrDefault(candidate =>
			string.Equals(OptionalString(candidate, "optionId"), optionId, StringComparison.Ordinal));
		if (option.ValueKind == System.Text.Json.JsonValueKind.Undefined) {
			EmitFailure(new AcpProtocolException($"'{optionId}' was not advertised for permission {requestId}."));
			return;
		}
		// Claude's clear-context options (no protocol marker names them) restart from the plan as requested.
		if (pending.Plan is { } plan && optionId.StartsWith("exit-plan-clear", StringComparison.Ordinal)) {
			try {
				if (PlanFileText(plan.Path) != plan.Text) {
					throw new AcpProtocolException("Clear context would discard your plan edits. Choose another option, or undo your edits.");
				}
			} catch (AcpProtocolException ex) {
				EmitFailure(ex);
				return;
			}
		}
		if (!CompleteDeferredClientRequest(
			requestId,
			AcpContent.Selected(optionId))) {
			EmitStaleInteraction(requestId, "permission");
			return;
		}
		ResolveInteraction(requestId, pending, PermissionStatus(option), answers: null);
		if (OptionalString(option, "kind") is "reject_once" or "reject_always") CompletePermissionTool(pending.Request);
	}

	internal void ResolveInput(
		string requestId,
		string action,
		IReadOnlyDictionary<string, IReadOnlyList<string>> answers) {
		if (action is not ("accept" or "decline" or "cancel")) {
			EmitFailure(new AcpProtocolException($"Unsupported ACP elicitation action '{action}'."));
			return;
		}
		if (!_pendingRequests.TryGetValue(requestId, out var pending) || pending.Kind is not ("input" or "url")) {
			EmitStaleInteraction(requestId, "input");
			return;
		}
		JsonObject? content = null;
		try {
			if (action == "accept") content = pending.Kind == "input"
				? AcpElicitationSchema.BuildElicitationContent(pending.Data, answers)
				: [];
		} catch (AcpProtocolException ex) {
			EmitFailure(ex);
			return;
		}
		var response = new JsonObject { ["action"] = action };
		if (action == "accept") response["content"] = content;
		// Output from the resumed agent belongs after the answer in the transcript.
		lock (_turnTransitionGate) {
			if (!CompleteDeferredClientRequest(requestId, response)) {
				EmitStaleInteraction(requestId, "input");
				return;
			}
			if (action == "accept" && pending.Kind == "input") CompleteContentStreams();
			ResolveInteraction(requestId, pending, action == "accept" ? "accepted" : action, action == "accept" ? answers : null);
		}
	}

	private void CompleteElicitation(System.Text.Json.JsonElement parameters) =>
		RequiredString(parameters, "elicitationId", "elicitation completion");

	private bool CancelPendingInteractions() {
		bool cancelled = false;
		foreach (var entry in _pendingRequests) {
			if (!_pendingRequests.TryRemove(entry.Key, out var pending)) continue;
			cancelled = true;
			CompletePermissionTool(pending.Request);
			try {
				if (pending.Kind == "permission") {
					CompleteDeferredClientRequest(
						entry.Key,
						AcpContent.Cancelled());
				} else {
					CompleteDeferredClientRequest(entry.Key, new JsonObject { ["action"] = "cancel" });
				}
			} catch (Exception ex) when (ex is InvalidOperationException or IOException) {
				// The process generation that owned the request is already gone.
			}
			ResolveInteraction(entry.Key, pending, "cancelled", answers: null);
		}
		bool cancelAuthentication;
		AgentInputResolved resolution;
		string? authenticationItemId;
		CancellationTokenSource? authenticationCancellation;
		lock (_gate) {
			cancelAuthentication = _authenticationPending;
			_authenticationPending = false;
			_authenticating = false;
			_authenticationOpensSession = false;
			authenticationItemId = _authenticationItemId;
			_authenticationItemId = null;
			authenticationCancellation = _authenticationCancellation;
			_authenticationCancellation = null;
			if (cancelAuthentication && authenticationItemId is not null) {
				_resolvedRequests.Add(authenticationItemId);
			}
			resolution = InputResolvedLocked(resuming: false);
			authenticationCancellation?.Cancel();
		}
		if (!cancelAuthentication) return cancelled;
		Observe(resolution);
		Emit(new AgentPaneMessage {
			Type = "authentication-resolved",
			ProviderId = Definition.Id,
			ThreadId = SessionId(),
			ItemId = authenticationItemId,
			RequestId = authenticationItemId,
			Status = "cancelled",
		});
		return true;
	}

	private void ResolveInteraction(
		string requestId,
		AcpPendingRequest pending,
		string status,
		IReadOnlyDictionary<string, IReadOnlyList<string>>? answers) {
		bool permission = pending.Kind == "permission";
		AgentEvent resolution;
		lock (_gate) {
			_resolvedRequests.Add(requestId);
			resolution = permission ? new AgentPermissionResolved(HasPendingInteractionLocked()) : InputResolvedLocked(resuming: false);
		}
		Observe(resolution);
		Emit(new AgentPaneMessage {
			Type = permission ? "approval-resolved" : "input-resolved",
			ProviderId = Definition.Id,
			ThreadId = pending.ThreadId,
			TurnId = pending.TurnId,
			ItemId = pending.ItemId,
			RequestId = requestId,
			Status = status,
			Answers = answers,
		});
	}

	private void EmitStaleInteraction(string requestId, string kind) {
		lock (_gate) {
			if (_resolvedRequests.Contains(requestId)) return;
		}
		EmitFailure(new AcpProtocolException($"ACP {kind} request '{requestId}' is no longer pending."));
	}

	// The outcome names the option the user chose.
	private static string PermissionStatus(System.Text.Json.JsonElement option) {
		string name = RequiredString(option, "name", "permission option");
		return OptionalString(option, "kind") switch {
			"allow_once" or "allow_always" => "Approved · " + name,
			"reject_once" or "reject_always" => "Declined · " + name,
			_ => name,
		};
	}

	// Compared as the adapter reads a plan: trimmed.
	private string PlanFileText(string path) {
		try {
			return _context.FileSystem.ReadAllText(path).Trim();
		} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
			throw new AcpProtocolException($"The plan file could not be read: {ex.Message}", ex);
		}
	}

	private AgentInputResolved InputResolvedLocked(bool resuming) =>
		new(HasPendingInteractionLocked(), resuming || _promptActive, HasBackgroundWorkLocked());

	private bool HasPendingInteractionLocked() => !_pendingRequests.IsEmpty || _authenticationPending;

	private bool CompleteDeferredClientRequest(string requestId, JsonObject response) {
		if (!_clientRequests.TryGetValue(requestId, out var state) || !state.TryComplete()) return false;
		_pendingRequests.TryRemove(requestId, out _);
		RespondToCompletedClientRequest(state, response, errorCode: null, errorMessage: null, errorData: null);
		return true;
	}
}
