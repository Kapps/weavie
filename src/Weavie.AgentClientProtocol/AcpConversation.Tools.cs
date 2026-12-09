using System.Text.Json;
using Weavie.Core.Agents;
using Weavie.Core.FileSystem;
using static Weavie.AgentClientProtocol.AcpJson;

namespace Weavie.AgentClientProtocol;

internal sealed partial class AcpConversation {
	private enum ToolUpdateSource { Initial, Update, Permission }

	private void UpdateTool(JsonElement update, bool initial) {
		lock (_turnTransitionGate) UpdateToolSerialized(update, initial);
	}

	// A tool that hands its work to a subagent session is announced only there; adapters still leak its metadata.
	private bool UnknownMetadataOnly(JsonElement update) {
		lock (_gate) {
			return !_tools.ContainsKey(RequiredString(update, "toolCallId", "tool call update"))
				&& update.EnumerateObject().All(property => property.Name is "sessionUpdate" or "toolCallId" or "_meta");
		}
	}

	private void UpdateToolSerialized(JsonElement update, bool initial) {
		if (!initial && UnknownMetadataOnly(update)) return;
		var tool = MergeTool(update, initial ? ToolUpdateSource.Initial : ToolUpdateSource.Update);
		if (tool.LocallyTerminalized || tool.Claimed) return;
		ObserveToolUsage(tool);
		ClaimBlock(tool);
		// Stopping a backgrounded command kills it, which its agent reports as a failure.
		if (tool is { Backgrounded: true, Status: "failed" } && Background.Stopped(tool.Id)) tool.Status = "cancelled";
		lock (_gate) {
			// A backgrounded tool's liveness is its async task's, so it never holds the turn.
			if (tool.Status is "completed" or "failed" || tool.Backgrounded) _activeTools.Remove(tool.Id);
			else _activeTools.Add(tool.Id);
		}

		bool completed = tool.Status is "completed" or "failed";
		if (!completed) Observe(new AgentActivityObserved(Activity(tool), AwaitingApproval: false));
		if (tool.MutationMetadataDisclosed || completed) {
			EnsureObservedMutation(tool);
		}
		if (completed) CompleteToolMutations(tool);
		if (tool is { Status: "completed", Wakeup: { } wakeup }) {
			tool.Wakeup = null;
			Background.ScheduleWakeup(wakeup);
		}

		bool settled = false;
		bool dispatchPending = false;
		if (completed) {
			lock (_gate) {
				if (!HasBackgroundWorkLocked() && !_promptActive && _cancelRequested) {
					_cancelRequested = false;
					dispatchPending = true;
				}
				if (!HasBackgroundWorkLocked() && !_promptActive
					&& (_waitingForBackground || tool.StartedObserved)) {
					_waitingForBackground = false;
					settled = true;
				}
			}
			if (settled) {
				Observe(new AgentTurnStopped(WillResume: false));
				CompleteContentStreams();
			}
		}
		PublishTool(tool);
		if (settled) SignalSettled();
		if (dispatchPending) DispatchPendingSubmission();
	}

	private void ObserveToolUsage(AcpToolState tool) {
		if (!tool.ExposureRecorded && tool.Status is "in_progress" or "completed" or "failed") {
			tool.ExposureRecorded = true;
			_turnUsage.Account.Record(new(Guid.NewGuid().ToString("N"), _turnUsage.Owner, "Tool execution",
				new(Definition.Id, null, "", false), "opaque", null));
		}
		if (tool.UsageSpan is null && tool.Status == "in_progress") {
			tool.Account = _turnUsage;
			tool.UsageSpan = new(Guid.NewGuid().ToString("N"), tool.Account.Owner, "Tools active", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), null);
			tool.Account.Account.Interval(tool.UsageSpan);
		} else if (tool.UsageSpan is { End: null } span && tool.Status is "completed" or "failed" or "cancelled") {
			tool.UsageSpan = span with { End = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() };
			tool.Account!.Account.Interval(tool.UsageSpan);
		}
	}

	private AcpToolState MergeTool(JsonElement update, ToolUpdateSource source) {
		string id = RequiredString(update, "toolCallId", "tool call update");
		AcpToolState tool;
		bool introduced;
		lock (_gate) {
			introduced = !_tools.TryGetValue(id, out tool!);
			if (introduced) {
				if (source == ToolUpdateSource.Update) {
					throw new AcpProtocolException($"ACP updated unknown tool call '{id}'.");
				}
				tool = new AcpToolState { Id = id, TurnId = TurnId() };
				_tools.Add(id, tool);
			}
			if (source == ToolUpdateSource.Initial) {
				if (tool.InitialReported) throw new AcpProtocolException($"ACP tool call '{id}' was started more than once.");
				tool.Title = RequiredString(update, "title", "tool call");
				tool.InitialReported = true;
			}
			if (tool.LocallyTerminalized || tool.Claimed) return tool;
			if (source != ToolUpdateSource.Permission) tool.NotificationReported = true;
			tool.Title = OptionalString(update, "title") ?? tool.Title;
			if (OptionalString(update, "kind") is { } kind) {
				tool.Kind = kind is "read" or "edit" or "delete" or "move" or "search" or "execute"
					or "think" or "fetch" or "switch_mode" or "other" ? kind : "other";
				tool.MutationMetadataDisclosed = true;
			} else {
				tool.Kind ??= "other";
			}
			if (OptionalString(update, "status") is { } status) {
				tool.Status = status is "pending" or "in_progress" or "completed" or "failed"
					? status
					: throw new AcpProtocolException($"Unsupported ACP tool status '{status}'.");
			} else {
				tool.Status ??= "pending";
			}
			tool.StartedAtMs ??= DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
			if (update.TryGetProperty("locations", out var locations) && locations.ValueKind == JsonValueKind.Array) {
				tool.Locations = ReadLocations(locations);
				tool.MutationMetadataDisclosed = true;
			}
			if (update.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array) {
				ReadToolContent(content, tool);
				if (tool.Diffs is { Count: > 0 }) tool.MutationMetadataDisclosed = true;
			}
			if (update.TryGetProperty("rawOutput", out var rawOutput)
				&& rawOutput.ValueKind != JsonValueKind.Null) {
				tool.Text = rawOutput.ValueKind == JsonValueKind.String
					? rawOutput.GetString()
					: rawOutput.GetRawText();
			}
			tool.Input = ToolRequestText(update) ?? tool.Input;
			tool.Name ??= OptionalString(update, "name");
			if (update.TryGetProperty("rawInput", out var rawInput) && rawInput.ValueKind == JsonValueKind.Object) {
				if (tool.Kind == "switch_mode") ReadPlanInput(rawInput, tool);
				if (tool.Name == "ScheduleWakeup") tool.Wakeup = rawInput.Clone();
			}
			// AIR markers are sticky: adapters send them once and drop repeats.
			tool.Backgrounded |= Air(update, "asyncTasks") is { ValueKind: JsonValueKind.Object } tasks
				&& tasks.TryGetProperty("backgrounded", out var backgrounded) && backgrounded.ValueKind == JsonValueKind.True;
			tool.Subagent |= Air(update, "subagent").ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null);
		}
		if (introduced) {
			CompleteContentStreams();
			_workedSinceReply = true;
		}
		return tool;
	}

	// With AIR planFile a mode switch names its plan file; an empty name marks the file released after approval.
	private static void ReadPlanInput(JsonElement rawInput, AcpToolState tool) {
		if (OptionalString(rawInput, "planFilePath") is not { } path) return;
		if (path.Length == 0) tool.PlanReleased = true;
		else tool.PlanFile = Path.IsPathFullyQualified(path)
			? path
			: throw new AcpProtocolException($"An ACP plan file path must be absolute: {path}");
	}

	private TerminalizedTool[] TerminalizeActiveToolsLocked(string status) => TerminalizeToolsLocked(status, static _ => true);

	private TerminalizedTool[] TerminalizeToolsLocked(string status, Func<AcpToolState, bool> scope) {
		var result = new List<TerminalizedTool>();
		foreach (var tool in _tools.Values.Where(tool => (_activeTools.Contains(tool.Id) || !tool.CompletedObserved) && scope(tool))) {
			tool.Status = status;
			tool.LocallyTerminalized = true;
			var completions = PendingMutationCompletions(tool);
			_activeTools.Remove(tool.Id);
			result.Add(new TerminalizedTool(tool, completions));
		}
		return [.. result];
	}

	private bool HasBackgroundWorkLocked() => _activeTools.Count > 0;

	private void ObserveTerminalizedTools(IEnumerable<TerminalizedTool> tools) {
		foreach (var terminalized in tools) {
			ObserveToolUsage(terminalized.Tool);
			CompleteToolMutations(terminalized.Tool, terminalized.CompletionMutations);
		}
	}

	private void PublishTerminalizedToolMessages(IEnumerable<TerminalizedTool> tools) {
		foreach (var terminalized in tools) {
			if (terminalized.Tool.NotificationReported) PublishTool(terminalized.Tool);
		}
	}

	private void EnsureObservedMutation(AcpToolState tool) {
		var mutation = Mutation(tool);
		string key = MutationKey(mutation);
		if (!tool.ObservedMutationKeys.Add(key)) return;
		tool.ObservedMutations.Add(mutation);
		Observe(new AgentToolStarting(mutation));
	}

	private static AgentMutation[] PendingMutationCompletions(AcpToolState tool) {
		var result = tool.ObservedMutations.Skip(tool.CompletedMutationCount).ToArray();
		tool.CompletedMutationCount = tool.ObservedMutations.Count;
		return result;
	}

	private static string MutationKey(AgentMutation mutation) => mutation switch {
		AgentMutation.None => "none",
		AgentMutation.File file => $"file:{file.Path}",
		AgentMutation.Files files => $"files:{string.Join('\n', files.Items.Select(file => file.Path))}",
		_ => throw new InvalidOperationException("Unknown agent mutation type."),
	};

	private void CompleteToolMutations(AcpToolState tool) => CompleteToolMutations(tool, PendingMutationCompletions(tool));

	private void CompleteToolMutations(AcpToolState tool, IReadOnlyList<AgentMutation> mutations) {
		foreach (var mutation in mutations) {
			var edits = Observe(new AgentToolCompleted(mutation)).EditLocations;
			if (edits.Count == 0) continue;
			tool.TrackedEdits ??= new(PathIdentity.Comparer);
			foreach (var edit in edits) tool.TrackedEdits[edit.Path] = edit;
			// A permission can be the only notification for a tool that really wrote a file.
			if (!tool.NotificationReported) EmitFileEdits(tool.TurnId, ToolItemId(tool.Id), tool.TrackedEdits.Values);
		}
	}

	private sealed class AcpToolState {
		public required string Id { get; init; }
		public required string TurnId { get; init; }
		public Core.Usage.ModelDispatch? Account { get; set; }
		public Core.Usage.UsageInterval? UsageSpan { get; set; }
		public string? Title { get; set; }
		public string? Name { get; set; }
		/// <summary>The input of Claude's ScheduleWakeup call, which arms or stops the conversation's wake-up.</summary>
		public JsonElement? Wakeup { get; set; }
		public string? Kind { get; set; }
		public string? Status { get; set; }
		public string? Text { get; set; }
		public string? Input { get; set; }
		public string? PlanFile { get; set; }
		public bool PlanReleased { get; set; }
		public bool Claimed { get; set; }
		public bool InitialReported { get; set; }
		public bool NotificationReported { get; set; }
		public bool LocallyTerminalized { get; set; }
		public bool Backgrounded { get; set; }
		public bool Subagent { get; set; }
		public bool Shown { get; set; }
		public bool ExposureRecorded { get; set; }
		public IReadOnlyList<AgentPaneLocation>? Locations { get; set; }
		public Dictionary<string, AgentEditLocation>? TrackedEdits { get; set; }
		public IReadOnlyList<AgentPaneDiff>? Diffs { get; set; }
		public IReadOnlyList<AgentPaneContent>? Content { get; set; }
		public string? TerminalId { get; set; }
		public long? StartedAtMs { get; set; }
		public bool MutationMetadataDisclosed { get; set; }
		public List<AgentMutation> ObservedMutations { get; } = [];
		public HashSet<string> ObservedMutationKeys { get; } = new(StringComparer.Ordinal);
		public int CompletedMutationCount { get; set; }
		public bool StartedObserved => ObservedMutations.Count > 0;
		public bool CompletedObserved => CompletedMutationCount == ObservedMutations.Count;
	}

}
