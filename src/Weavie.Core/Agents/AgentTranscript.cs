namespace Weavie.Core.Agents;

/// <summary>Who produced one transcript entry.</summary>
public enum AgentTranscriptRole {
	/// <summary>A prompt the user, another session, or an armed script submitted.</summary>
	User,

	/// <summary>Text the agent replied with.</summary>
	Agent,

	/// <summary>A tool the agent ran, by summary; never its output.</summary>
	Tool,

	/// <summary>A failure the provider reported.</summary>
	Error,
}

/// <summary>One provider-neutral entry of a conversation.</summary>
/// <param name="Role">Who produced the entry.</param>
/// <param name="Text">Its text, or a tool's summary.</param>
/// <param name="Status">The provider's status for the entry, when reported.</param>
/// <param name="Origin">Who sent a user entry, when the user did not type it.</param>
public sealed record AgentTranscriptEntry(AgentTranscriptRole Role, string Text, string? Status, AgentTurnOrigin? Origin);

/// <summary>Projects conversation rows onto prompts, replies, tools, and errors.</summary>
public static class AgentTranscript {
	/// <summary>
	/// Folds the already-scoped <paramref name="journal"/> and omits thoughts and UI metadata. A finding reads as the
	/// agent's words, its call path included, from its latest state in <paramref name="blocks"/>.
	/// </summary>
	public static IReadOnlyList<AgentTranscriptEntry> FromPaneJournal(IReadOnlyList<AgentPaneMessage> journal, IReadOnlyList<AgentBlockState> blocks) {
		ArgumentNullException.ThrowIfNull(blocks);
		var ledger = AgentPaneLedger.Of(journal);
		var findings = blocks.Where(state => state.Block.Finding is not null).ToDictionary(AgentBlockReferences.Key, state => state.Block);
		var entries = new List<AgentTranscriptEntry>();
		for (int index = 0; index < ledger.Count; index++) {
			if (Project(ledger.EntryAt(index).Message, findings) is { } entry) entries.Add(entry);
		}
		return entries;
	}

	private static AgentTranscriptEntry? Project(
		AgentPaneMessage message, Dictionary<(string ProviderId, string? ConversationId, string BlockId), AgentBlock> findings) {
		if (AgentBlockReferences.IsBlockRow(message)) {
			return findings.TryGetValue((message.ProviderId, message.ConversationId, message.BlockId!), out var finding)
				? new(AgentTranscriptRole.Agent, string.Join("\n\n", new[] { finding.Title, finding.Finding!.Say, Points(finding.Finding.Points, 0), Frames(finding.Finding.Path), finding.Finding.Detail }.OfType<string>()), null, null)
				: null;
		}
		return message switch {
			{ Type: "user-message" or "user-command" or "user-steer", Text: { Length: > 0 } text } =>
				new(AgentTranscriptRole.User, text, null, message.Origin),
			{ ItemType: AgentBlockReferences.FindingUpdate, Text: { } change } =>
				new(AgentTranscriptRole.Agent, $"Finding '{message.BlockId}' updated: {change}", null, null),
			{ ItemType: "agentMessage", Text: { Length: > 0 } text } => new(AgentTranscriptRole.Agent, text, message.Status, null),
			{ ItemType: "tool", Summary: { } summary } => new(AgentTranscriptRole.Tool, summary, message.Status, null),
			{ Type: "error", Text: { } text } => new(AgentTranscriptRole.Error, text, null, null),
			_ => null,
		};
	}

	// One line a point, indented by level: "- head: text (where) [mark]".
	private static string? Points(IReadOnlyList<AgentFindingPoint>? points, int level) => points is null ? null : string.Join("\n", points.Select(point =>
		string.Join("\n", new[] {
			$"{new string(' ', level * 2)}- {point.Head}: {point.Text}{(point.Where is { } where ? $" ({where})" : "")}{(point.Mark is { } mark ? $" [{mark}]" : "")}",
			Points(point.Points, level + 1),
		}.OfType<string>())));

	private static string? Frames(AgentCallPath? path) => path is null ? null : string.Join("\n", [
		.. new[] { path.Title }.OfType<string>(),
		.. path.Frames.Select((frame, index) =>
			$"{index + 1}. {frame.Path}:{frame.Line} {frame.Token}: {frame.Text}{(frame.Flag is { } flag ? $" ({flag})" : "")}"),
	]);
}
