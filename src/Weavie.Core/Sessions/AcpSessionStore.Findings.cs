using System.Text.Json;
using Microsoft.Data.Sqlite;
using Weavie.Core.Agents;

namespace Weavie.Core.Sessions;

public sealed partial class AcpSessionStore {
	/// <summary>Reads the full rich evidence captured by one pin or correction.</summary>
	public AgentBlock ReadFindingRevision(string providerId, string workspace, string? conversationId, string blockId, string revision) =>
		Execute(connection => {
			using var command = BlockCommand(connection, providerId, workspace,
				"SELECT state FROM finding_revisions WHERE owner = $owner AND conversation = $conversation AND block = $id AND revision = $revision",
				conversationId, blockId);
			command.Parameters.AddWithValue("$revision", revision);
			return command.ExecuteScalar() is string body
				? JsonSerializer.Deserialize(body, AgentBlockJson.Default.AgentBlock) ?? throw new JsonException("Empty finding revision.")
				: throw new KeyNotFoundException("This finding revision is no longer stored.");
		});

	// Earlier journals kept one body per finding. Attach it to the last actual pin, before a new repin can replace it.
	private static void CaptureRetainedFindings(SqliteCommand command) {
		command.CommandText = """
			CREATE TEMP TABLE retained_pins AS
			WITH legacy AS MATERIALIZED (
				SELECT owner, conversation, id FROM blocks WHERE json_type(state,'$.finding') = 'object'
					AND json_extract(state,'$.findingRevision') IS NULL AND coalesce(json_extract(state,'$.evidenceUnavailable'),0) = 0
			)
			SELECT b.owner, b.conversation, b.id, max(e.sequence) AS sequence, lower(hex(randomblob(16))) AS revision
			FROM (SELECT DISTINCT owner FROM legacy) o CROSS JOIN pane_events e ON e.owner = o.owner
			CROSS JOIN legacy b ON b.owner = e.owner AND b.id = json_extract(e.message,'$.BlockId')
				AND b.conversation = coalesce(json_extract(e.message,'$.ConversationId'),'')
			WHERE json_extract(e.message,'$.Type') = 'item-completed' AND json_extract(e.message,'$.ItemType') IN ('block','findingUpdate')
			GROUP BY b.owner, b.conversation, b.id;
			UPDATE blocks AS b SET state = json_set(b.state,'$.findingRevision',p.revision)
			FROM retained_pins p WHERE (b.owner,b.conversation,b.id) = (p.owner,p.conversation,p.id);
			INSERT INTO finding_revisions
			SELECT p.owner,p.conversation,p.id,p.revision,b.state FROM retained_pins p JOIN blocks b USING(owner,conversation,id);
			UPDATE pane_events AS e SET message = json_set(e.message,'$.FindingRevision',p.revision,'$.Summary',json_extract(b.state,'$.title'))
			FROM retained_pins p JOIN blocks b USING(owner,conversation,id) WHERE e.sequence = p.sequence;
			DROP TABLE retained_pins;
			""";
		command.ExecuteNonQuery();
	}

	// Replace keeps the last surviving pin as the inline card, even when the cut drops only a correction.
	private static void RestoreFindingRevisions(SqliteCommand command, AgentPaneLedger ledger) {
		var events = Enumerable.Range(0, ledger.Count).Select(index => ledger.EntryAt(index).Message)
			.Where(row => row.Type == "item-completed" && row.BlockId is not null
				&& (row.ItemType == AgentBlockReferences.FindingUpdate || row is { ItemType: "block", Category: "finding" })).ToList();
		using var restore = command.Connection!.CreateCommand();
		restore.Transaction = command.Transaction;
		restore.Parameters.AddWithValue("$owner", command.Parameters["$owner"].Value);
		var conversation = restore.Parameters.Add("$conversation", SqliteType.Text);
		var block = restore.Parameters.Add("$id", SqliteType.Text);
		var revision = restore.Parameters.Add("$revision", SqliteType.Text);
		var body = restore.Parameters.Add("$body", SqliteType.Text);
		foreach (var group in events.GroupBy(row => (row.ConversationId, row.BlockId))) {
			var last = group.Last();
			conversation.Value = Column(last.ConversationId);
			block.Value = last.BlockId!;
			if (last.FindingRevision is { } captured) {
				revision.Value = captured;
				restore.CommandText = "SELECT state FROM finding_revisions WHERE owner = $owner AND conversation = $conversation AND block = $id AND revision = $revision";
				body.Value = restore.ExecuteScalar() as string ?? throw new JsonException("Missing retained finding revision.");
			} else {
				// Older journals kept only the latest body. If that event was cut, only its predecessor's metadata survives.
				restore.CommandText = """
					SELECT message FROM pane_events WHERE owner = $owner AND json_extract(message,'$.BlockId') = $id
					AND coalesce(json_extract(message,'$.ConversationId'),'') = $conversation
					AND json_extract(message,'$.ItemType') IN ('block','findingUpdate') ORDER BY sequence DESC LIMIT 1
					""";
				if (restore.ExecuteScalar() is not string json || JsonSerializer.Deserialize(json, AcpStateJson.Default.AgentPaneMessage) is not { } previous
					|| AgentPaneIdentity.ItemKey(previous) == AgentPaneIdentity.ItemKey(last)) continue;
				body.Value = JsonSerializer.Serialize(AgentBlockReferences.UnrecordedFinding(last), AgentBlockJson.Default.AgentBlock);
			}
			restore.CommandText = "UPDATE blocks SET state = $body WHERE owner = $owner AND conversation = $conversation AND id = $id";
			restore.ExecuteNonQuery();
		}
		restore.CommandText = "DELETE FROM finding_revisions WHERE owner = $owner AND revision NOT IN (SELECT value FROM json_each($kept))";
		restore.Parameters.AddWithValue("$kept", JsonSerializer.Serialize([.. events.Select(row => row.FindingRevision).OfType<string>()], AcpStateJson.Default.StringArray));
		restore.ExecuteNonQuery();
	}
}
