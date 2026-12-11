using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Weavie.Core.Usage;

namespace Weavie.Core.Sessions;

public sealed partial class AcpSessionStore {
	private readonly Lock _accountAdmissions = new();
	private readonly Dictionary<(string Session, string Workspace), WeakReference<SessionUsageAccount>> _accounts = [];

	/// <summary>Attaches a session endpoint to the account held by its in-flight dispatches.</summary>
	public SessionUsageAccount AttachUsage(string session, string workspace, TimeProvider time, bool structured, bool previouslyActive) {
		var key = (session, NormalizeWorkspace(workspace));
		lock (_accountAdmissions) {
			if (_accounts.TryGetValue(key, out var reference) && reference.TryGetTarget(out var account)) {
				account.SetProvider(structured, workspace);
				return account;
			}
			var opened = new SessionUsageAccount(this, session, workspace, time, structured, previouslyActive);
			_accounts[key] = new(opened);
			return opened;
		}
	}

	internal (bool Historic, long Since, bool Terminal, string Identity) OpenUsage(string owner, string workspace, long now, bool structured, bool previouslyActive) => Execute(connection => {
		using var transaction = connection.BeginTransaction();
		using var command = connection.CreateCommand();
		command.Transaction = transaction;
		command.Parameters.AddWithValue("$owner", owner);
		command.Parameters.AddWithValue("$cwd", NormalizeWorkspace(workspace));
		command.Parameters.AddWithValue("$now", now);
		command.Parameters.AddWithValue("$terminal", !structured);
		command.Parameters.AddWithValue("$previous", previouslyActive);
		command.CommandText = """
			INSERT OR IGNORE INTO model_accounts SELECT $owner, $previous OR EXISTS(SELECT 1 FROM pane_events WHERE json_extract(owner,'$[1]')=$cwd)
				OR EXISTS(SELECT 1 FROM conversations WHERE json_extract(owner,'$[1]')=$cwd AND json_extract(state,'$.TurnNumber')>0), $now, $terminal, hex(randomblob(16));
			UPDATE model_accounts SET terminal=1 WHERE owner=$owner AND $terminal;
			SELECT historic,since,terminal,identity FROM model_accounts WHERE owner=$owner;
			""";
		using var reader = command.ExecuteReader();
		reader.Read();
		var history = (reader.GetBoolean(0), reader.GetInt64(1), reader.GetBoolean(2), reader.GetString(3));
		reader.Close();
		transaction.Commit();
		return history;
	});

	internal void SaveVisit(string owner, string identity, UsageVisit visit) =>
		SaveFact("model_visits", owner, identity, $"{visit.Run}/{visit.Id}", visit, ModelAttemptJson.Default.UsageVisit);
	internal UsageVisit[] ReadVisits(string owner) => ReadFacts("model_visits", owner, ModelAttemptJson.Default.UsageVisit);
	internal void SaveInterval(string owner, string identity, UsageInterval span) =>
		SaveFact("model_intervals", owner, identity, span.Id, span, ModelAttemptJson.Default.UsageInterval);
	internal UsageInterval[] ReadIntervals(string owner) => ReadFacts("model_intervals", owner, ModelAttemptJson.Default.UsageInterval);
	internal void SaveAttempt(string owner, string identity, ModelAttempt attempt) =>
		SaveFact("model_attempts", owner, identity, attempt.Id, attempt, ModelAttemptJson.Default.ModelAttempt);
	internal ModelAttempt[] ReadAttempts(string owner) => ReadFacts("model_attempts", owner, ModelAttemptJson.Default.ModelAttempt);

	private void SaveFact<T>(string table, string owner, string identity, string id, T value, JsonTypeInfo<T> type) => Execute(connection => {
		using var command = connection.CreateCommand();
		command.CommandText = $"INSERT INTO {table} SELECT $owner,$id,$data FROM model_accounts WHERE owner=$owner AND identity=$identity ON CONFLICT(owner,id) DO UPDATE SET data=excluded.data";
		command.Parameters.AddWithValue("$owner", owner);
		command.Parameters.AddWithValue("$identity", identity);
		command.Parameters.AddWithValue("$id", id);
		command.Parameters.AddWithValue("$data", JsonSerializer.Serialize(value, type));
		return command.ExecuteNonQuery();
	});

	private T[] ReadFacts<T>(string table, string owner, JsonTypeInfo<T> type) => Execute(connection => {
		using var command = connection.CreateCommand();
		command.CommandText = $"SELECT data FROM {table} WHERE owner=$owner ORDER BY rowid";
		command.Parameters.AddWithValue("$owner", owner);
		using var reader = command.ExecuteReader();
		var facts = new List<T>();
		while (reader.Read()) facts.Add(JsonSerializer.Deserialize(reader.GetString(0), type)!);
		return facts.ToArray();
	});

	internal string UsageKey(string session, string workspace) => Owner(session, workspace);

	[JsonSerializable(typeof(UsageVisit))]
	[JsonSerializable(typeof(UsageInterval))]
	[JsonSerializable(typeof(ModelAttempt))]
	private sealed partial class ModelAttemptJson : JsonSerializerContext;
}
