using Weavie.Core.Agents;

namespace Weavie.AgentClientProtocol;

// A block tool's result carries a token Weavie wrote; the conversation that sees it on its own tool row turns that
// row into the block (show, first pin) or a re-pin's change, or removes it (update). See docs/specs/acp-rich-content/design.md.
internal sealed partial class AcpConversation {
	private void BindBlocks() {
		if (_ownsBinding) _binding.Tools.Blocks.Bind(_port.Block, _port.Dashboard);
	}

	private void ClaimBlock(AcpToolState tool) {
		if (_binding.Tools.Blocks.Take(tool.Text, tool.Content) is not { } operation) return;
		if (!_ownsBinding) {
			Notice($"Blocks from subagents are not shown, so {Noun(operation)} '{operation.Id}' was not {Verb(operation)}.");
			// Its result says the user has the finding, which the notice contradicts, so the row goes.
			if (operation is AgentBlockOperation.Pin) {
				tool.Claimed = true;
				if (tool.Shown) Emit(Retraction(tool.TurnId, ToolItemId(tool.Id)));
			}
			return;
		}
		tool.Claimed = true;
		tool.Status = "completed";
		tool.Input = null;
		tool.Text = null;
		tool.Content = null;
		var retraction = Retraction(tool.TurnId, ToolItemId(tool.Id));
		var rows = BlockRows(operation, ToolMessage(tool) with { Type = "item-completed", BlockId = operation.Id, Summary = null, Text = null, Content = null });
		if (rows.Count == 0) rows = [retraction];
		if (_port.CommitBlock(Continuation, operation, rows)) {
			foreach (var written in rows) TrackTurnItem(written);
			return;
		}
		Emit(retraction);
		Notice(operation switch {
			AgentBlockOperation.Show => $"Block '{operation.Id}' was already shown, so this call changed nothing.",
			AgentBlockOperation.Pin when _port.Block(operation.Id) is { Finding: not null } =>
				$"Finding '{operation.Id}' was pinned twice at once, so the second pin was not applied.",
			AgentBlockOperation.Pin => $"'{operation.Id}' became a chart or table before this pin landed, so the finding was not pinned.",
			_ => $"Block '{operation.Id}' changed or was removed before this update landed, so it was not applied.",
		});
	}

	internal AgentBlock? Block(string id) => _port.Block(id);

	internal AgentPaneMessage? Dashboard(string id) => _port.Dashboard(id);

	/// <summary>Applies a block operation that no tool row of the agent's carries; false when it can't land now.</summary>
	internal bool ApplyDirect(AgentBlockOperation operation) {
		lock (_turnTransitionGate) {
			// A rewind keeps only the history before its cut, so a block landing while one is staged would vanish; a
			// conversation not yet ready is a restart's successor, whose history is still being replayed.
			if (Rewinding || !Ready) return false;
			var rows = BlockRows(operation, new() {
				Type = "item-completed",
				ProviderId = Definition.Id,
				ThreadId = SessionId(),
				TurnId = TurnId(),
				ItemId = $"script-block:{operation.Id}",
				BlockId = operation.Id,
				Status = "completed",
			});
			// The block's row keeps its id, so a change gets a row of its own.
			if (rows is [{ ItemType: AgentBlockReferences.FindingUpdate } change]) rows = [change with { ItemId = $"{change.ItemId}:{Guid.NewGuid():n}" }];
			return _port.CommitBlock(Continuation, operation, rows);
		}
	}

	// The rows an operation commits on its row: a new block's (under its dashboard), a re-pin's change, or none.
	private IReadOnlyList<AgentPaneMessage> BlockRows(AgentBlockOperation operation, AgentPaneMessage shown) {
		var created = operation switch {
			AgentBlockOperation.Show show => show.Block,
			AgentBlockOperation.Pin pin when _port.Block(pin.Id) is null => pin.Block,
			_ => null,
		};
		if (created is not null) {
			var row = shown with { ItemType = "block", Category = created.Kind, Summary = created.Title };
			return operation is AgentBlockOperation.Show { Dashboard: { } dashboard }
				? AgentDashboards.Rows(_port.Dashboard(dashboard.Id), dashboard, row)
				: AgentDashboards.Loose(row);
		}
		// A replaced finding keeps its row above; its pin's row says what changed, at the turn that changed it.
		return operation is AgentBlockOperation.Pin { Change: { } change }
			? [shown with { ItemType = AgentBlockReferences.FindingUpdate, Category = null, Text = change }]
			: [];
	}

	// An agent that never reports a block call's result on its row can't show blocks; say so instead of staying silent.
	private void NoticeUnclaimedBlocks() {
		if (!_ownsBinding) return;
		foreach (var operation in _binding.Tools.Blocks.Drain()) {
			Notice($"{Definition.Name} did not report the result of {AgentBlockRules.ToolOf(operation)}, "
				+ $"so {Noun(operation)} '{operation.Id}' was not {Verb(operation)}.");
		}
	}

	private static string Noun(AgentBlockOperation operation) => operation is AgentBlockOperation.Pin ? "finding" : "block";

	private static string Verb(AgentBlockOperation operation) => operation switch {
		AgentBlockOperation.Show => "shown",
		AgentBlockOperation.Pin => "pinned",
		_ => "updated",
	};
}
