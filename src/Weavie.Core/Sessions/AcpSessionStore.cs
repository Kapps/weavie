using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Data.Sqlite;
using Weavie.Core.Agents;
using Weavie.Core.FileSystem;

namespace Weavie.Core.Sessions;

/// <summary>Transactional ACP continuation identities and the display events observed by Weavie.</summary>
public sealed partial class AcpSessionStore(string path) {
	private readonly Lock _gate = new();
	private bool _schemaReady;

	/// <summary>The private database backing this store.</summary>
	public string FilePath { get; } = Path.GetFullPath(path);

	/// <summary>Returns every continuation descriptor owned by this provider and workspace.</summary>
	public IReadOnlyList<AcpConversationState> ReadConversations(string providerId, string workspace) =>
		Read(AcpStateJson.Default.AcpConversationState, providerId, workspace, "SELECT state FROM conversations WHERE owner = $owner");

	/// <summary>Reads the ordered display journal, including side conversations.</summary>
	public IReadOnlyList<AgentPaneMessage> ReadMessages(string providerId, string workspace) =>
		Read(AcpStateJson.Default.AgentPaneMessage, providerId, workspace, "SELECT message FROM pane_events WHERE owner = $owner ORDER BY sequence");

	/// <summary>Returns the exact primary provider session, when one has been established.</summary>
	public string? Resolve(string providerId, string workspace) =>
		ReadConversations(providerId, workspace).SingleOrDefault(state => state.ConversationId.Length == 0)?.SessionId;

	/// <summary>Returns the last allocated primary turn.</summary>
	public long ResolveTurnNumber(string providerId, string workspace) =>
		ReadConversations(providerId, workspace).SingleOrDefault(state => state.ConversationId.Length == 0)?.TurnNumber ?? 0;

	/// <summary>Stores a continuation identity without publishing a display event.</summary>
	public void Save(string providerId, string workspace, AcpConversationState state) =>
		Save(providerId, workspace, state, []);

	/// <summary>Commits continuation state and its display events together before they are published.</summary>
	public void Save(string providerId, string workspace, AcpConversationState state, IReadOnlyList<AgentPaneMessage> messages) =>
		Commit(providerId, workspace, state, messages, null);

	/// <summary>Commits a conversation's rows, continuation and block evidence in one transaction.</summary>
	public void Commit(string providerId, string workspace, AcpConversationState? state, IReadOnlyList<AgentPaneMessage> messages, AcpBlockWrite? block) {
		ArgumentNullException.ThrowIfNull(messages);
		Execute(connection => {
			using var transaction = connection.BeginTransaction();
			using var command = connection.CreateCommand();
			command.Transaction = transaction;
			command.Parameters.AddWithValue("$owner", Owner(providerId, workspace));
			if (state is not null) {
				ArgumentOutOfRangeException.ThrowIfNegative(state.TurnNumber);
				command.CommandText = "INSERT INTO conversations VALUES ($owner, $id, $state) ON CONFLICT(owner, id) DO UPDATE SET state = excluded.state";
				command.Parameters.AddWithValue("$id", state.ConversationId);
				command.Parameters.AddWithValue("$state", JsonSerializer.Serialize(state, AcpStateJson.Default.AcpConversationState));
				command.ExecuteNonQuery();
			}
			foreach (var row in messages) {
				if (row is not { Type: "item-retracted", BlockId: { } id }) continue;
				using var remove = BlockCommand(connection, providerId, workspace, DeleteBlockSql, row.ConversationId, id);
				remove.Transaction = transaction;
				if (row.ItemType != "block") {
					if (row.FindingRevision is not { } revision) continue;
					remove.CommandText = "DELETE FROM finding_revisions WHERE owner = $owner AND conversation = $conversation AND block = $id AND revision = $revision";
					remove.Parameters.AddWithValue("$revision", revision);
				}
				remove.ExecuteNonQuery();
			}
			if (block is not null) WriteBlock(transaction, workspace, block, messages);
			InsertMessages(command, messages);
			transaction.Commit();
			return true;
		});
	}

	/// <summary>Deletes one continuation identity, keeping its display events.</summary>
	public void Forget(string providerId, string workspace, string conversationId) => Execute(connection => {
		using var command = connection.CreateCommand();
		command.CommandText = "DELETE FROM conversations WHERE owner = $owner AND id = $id";
		command.Parameters.AddWithValue("$owner", Owner(providerId, workspace));
		command.Parameters.AddWithValue("$id", conversationId);
		command.ExecuteNonQuery();
		return true;
	});

	/// <summary>Commits display events owned by no persisted continuation, such as a subagent's.</summary>
	public void Append(string providerId, string workspace, IReadOnlyList<AgentPaneMessage> messages) =>
		Commit(providerId, workspace, null, messages, null);

	/// <summary>Atomically replaces every continuation identity and the whole display history for this owner.</summary>
	public void Replace(string providerId, string workspace, IReadOnlyList<AcpConversationState> states, IReadOnlyList<AgentPaneMessage> messages) {
		ArgumentNullException.ThrowIfNull(states);
		ArgumentNullException.ThrowIfNull(messages);
		Execute(connection => {
			using var transaction = connection.BeginTransaction();
			using var command = connection.CreateCommand();
			command.Transaction = transaction;
			command.Parameters.AddWithValue("$owner", Owner(providerId, workspace));
			PruneBlocks(command, providerId, messages);
			command.CommandText = "DELETE FROM conversations WHERE owner = $owner; DELETE FROM pane_events WHERE owner = $owner";
			command.ExecuteNonQuery();
			command.CommandText = "INSERT INTO conversations VALUES ($owner, $id, $state)";
			var id = command.Parameters.Add("$id", SqliteType.Text);
			var state = command.Parameters.Add("$state", SqliteType.Text);
			foreach (var value in states) {
				ArgumentOutOfRangeException.ThrowIfNegative(value.TurnNumber);
				id.Value = value.ConversationId;
				state.Value = JsonSerializer.Serialize(value, AcpStateJson.Default.AcpConversationState);
				command.ExecuteNonQuery();
			}
			command.Parameters.Remove(id);
			command.Parameters.Remove(state);
			InsertMessages(command, messages);
			transaction.Commit();
			return true;
		});
	}

	/// <summary>Deletes display and continuation data for every provider attached to a deleted workspace.</summary>
	public void ClearWorkspace(string workspace) {
		string cwd = NormalizeWorkspace(workspace);
		lock (_accountAdmissions) {
			Execute(connection => {
				using var transaction = connection.BeginTransaction();
				using var command = connection.CreateCommand();
				command.Transaction = transaction;
				command.CommandText = """
					DELETE FROM conversations WHERE json_extract(owner, '$[1]') = $cwd;
					DELETE FROM pane_events WHERE json_extract(owner, '$[1]') = $cwd;
					DELETE FROM model_intervals WHERE json_extract(owner, '$[1]') = $cwd;
					DELETE FROM model_visits WHERE json_extract(owner, '$[1]') = $cwd;
					DELETE FROM model_attempts WHERE json_extract(owner, '$[1]') = $cwd;
					DELETE FROM model_accounts WHERE json_extract(owner, '$[1]') = $cwd;
					DELETE FROM blocks WHERE json_extract(owner, '$[1]') = $cwd;
					DELETE FROM finding_revisions WHERE json_extract(owner, '$[1]') = $cwd;
					DELETE FROM block_sources WHERE json_extract(owner, '$[1]') = $cwd;
					""";
				command.Parameters.AddWithValue("$cwd", cwd);
				command.ExecuteNonQuery();
				transaction.Commit();
				return true;
			});
			foreach (var key in _accounts.Keys.Where(key => key.Workspace == cwd).ToArray()) _accounts.Remove(key);
		}
	}

	private static void InsertMessages(SqliteCommand command, IReadOnlyList<AgentPaneMessage> messages) {
		command.CommandText = "INSERT INTO pane_events(owner, message) VALUES ($owner, $message)";
		var message = command.Parameters.Add("$message", SqliteType.Text);
		foreach (var value in messages) {
			message.Value = JsonSerializer.Serialize(value, AcpJournalJson.Default.AgentPaneMessage);
			command.ExecuteNonQuery();
		}
	}

	private IReadOnlyList<T> Read<T>(JsonTypeInfo<T> type, string providerId, string workspace, string query) => Execute(connection => {
		using var command = connection.CreateCommand();
		command.CommandText = query;
		command.Parameters.AddWithValue("$owner", Owner(providerId, workspace));
		using var reader = command.ExecuteReader();
		var values = new List<T>();
		while (reader.Read()) {
			var value = JsonSerializer.Deserialize(reader.GetString(0), type)
				?? throw new JsonException("The saved ACP conversation contains a null record.");
			if (value is AcpConversationState state && (state.ConversationId is null || state.InitialPrompt is null
				|| state.SessionId == string.Empty || state.TurnNumber < 0 || state.AnchorTurnNumber < 0
				|| state.PlanTurns is null || state.PlanTurns.Any(pair => string.IsNullOrEmpty(pair.Key) || string.IsNullOrEmpty(pair.Value)))) {
				throw new JsonException("The saved ACP continuation state is invalid.");
			}
			values.Add(value);
		}
		return values;
	});

	private T Execute<T>(Func<SqliteConnection, T> operation) {
		lock (_gate) {
			try {
				SecureFile.CreateDirectory(Path.GetDirectoryName(FilePath)!);
				using var connection = new SqliteConnection(new SqliteConnectionStringBuilder {
					DataSource = FilePath,
					Pooling = false,
				}.ToString());
				connection.Open();
				SecureFile.Restrict(FilePath);
				if (!_schemaReady) {
					using var schema = connection.CreateCommand();
					schema.CommandText = """
						CREATE TABLE IF NOT EXISTS conversations (owner TEXT NOT NULL, id TEXT NOT NULL, state TEXT NOT NULL, PRIMARY KEY(owner, id));
						CREATE TABLE IF NOT EXISTS pane_events (sequence INTEGER PRIMARY KEY AUTOINCREMENT, owner TEXT NOT NULL, message TEXT NOT NULL);
						CREATE INDEX IF NOT EXISTS pane_owner ON pane_events(owner, sequence);
						CREATE TABLE IF NOT EXISTS model_attempts (owner TEXT NOT NULL, id TEXT NOT NULL, data TEXT NOT NULL, PRIMARY KEY(owner,id));
						CREATE TABLE IF NOT EXISTS model_intervals (owner TEXT NOT NULL, id TEXT NOT NULL, data TEXT NOT NULL, PRIMARY KEY(owner,id));
						CREATE TABLE IF NOT EXISTS model_visits (owner TEXT NOT NULL, id TEXT NOT NULL, data TEXT NOT NULL, PRIMARY KEY(owner,id));
						CREATE TABLE IF NOT EXISTS model_accounts (owner TEXT PRIMARY KEY, historic INTEGER NOT NULL, since INTEGER NOT NULL, terminal INTEGER NOT NULL, identity TEXT NOT NULL);
						CREATE TABLE IF NOT EXISTS blocks (owner TEXT NOT NULL, conversation TEXT NOT NULL, id TEXT NOT NULL, state TEXT NOT NULL, PRIMARY KEY(owner, conversation, id));
						CREATE TABLE IF NOT EXISTS finding_revisions (owner TEXT NOT NULL, conversation TEXT NOT NULL, block TEXT NOT NULL, revision TEXT NOT NULL, state TEXT NOT NULL, PRIMARY KEY(owner, conversation, block, revision));
						CREATE TABLE IF NOT EXISTS block_sources (owner TEXT NOT NULL, conversation TEXT NOT NULL, block TEXT NOT NULL, hash TEXT NOT NULL, text TEXT NOT NULL, PRIMARY KEY(owner, conversation, block, hash));
						""";
					schema.ExecuteNonQuery();
					Migrate(connection);
					_schemaReady = true;
				}
				return operation(connection);
			} catch (Exception error) when (error is SqliteException or JsonException or IOException or UnauthorizedAccessException) {
				throw new AcpSessionStoreException($"Could not read or save the ACP conversation in '{FilePath}': {error.Message}", error);
			}
		}
	}

	// Each migration runs once, in the same transaction as its version stamp.
	private static void Migrate(SqliteConnection connection) {
		using var version = connection.CreateCommand();
		version.CommandText = "PRAGMA user_version";
		long current = (long)version.ExecuteScalar()!;
		if (current >= 2) return;
		using var transaction = connection.BeginTransaction();
		using var migrate = connection.CreateCommand();
		migrate.Transaction = transaction;
		if (current < 1) {
			migrate.CommandText = """UPDATE pane_events SET message = json_remove(message, '$.Sender') WHERE message LIKE '%"Sender":%';""";
			migrate.ExecuteNonQuery();
		}
		CaptureRetainedFindings(migrate);
		migrate.CommandText = "PRAGMA user_version = 2";
		migrate.ExecuteNonQuery();
		transaction.Commit();
	}

	private static string Owner(string providerId, string workspace) {
		ArgumentException.ThrowIfNullOrEmpty(providerId);
		return JsonSerializer.Serialize([providerId, NormalizeWorkspace(workspace)], AcpStateJson.Default.StringArray);
	}

	private static string NormalizeWorkspace(string workspace) {
		ArgumentException.ThrowIfNullOrEmpty(workspace);
		string cwd = PathIdentity.Normalize(workspace);
		return OperatingSystem.IsWindows() ? cwd.ToUpperInvariant() : cwd;
	}

	[JsonSourceGenerationOptions(UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
	[JsonSerializable(typeof(AcpConversationState))]
	[JsonSerializable(typeof(AgentPaneMessage))]
	[JsonSerializable(typeof(string[]))]
	private sealed partial class AcpStateJson : JsonSerializerContext;

	// The display journal omits nulls; it is read back through AcpStateJson.
	[JsonSourceGenerationOptions(
		UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
		DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
	[JsonSerializable(typeof(AgentPaneMessage))]
	private sealed partial class AcpJournalJson : JsonSerializerContext;
}

/// <summary>Reports a conversation-storage failure without replacing or discarding saved data.</summary>
public sealed class AcpSessionStoreException(string message, Exception innerException) : IOException(message, innerException);
