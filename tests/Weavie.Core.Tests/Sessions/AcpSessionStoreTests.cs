using Microsoft.Data.Sqlite;
using Weavie.Core.Agents;
using Weavie.Core.Sessions;
using Xunit;

namespace Weavie.Core.Tests;

public sealed class AcpSessionStoreTests : IDisposable {
	private readonly string _directory = Path.Combine(Path.GetTempPath(), "weavie-transcript-" + Guid.NewGuid().ToString("N"));
	private string Database => Path.Combine(_directory, "conversations.db");

	[Fact]
	public void RewindRetainsOnlySurvivingFindingBodiesAndAllowsANewCorrection() {
		var store = new AcpSessionStore(Database);
		var first = Message("item-completed", "") with { ItemId = "pin", ItemType = "block", Category = "finding", BlockId = "a", Summary = "First", FindingRevision = "r1" };
		var second = first with { ItemId = "correction", ItemType = "findingUpdate", Summary = "Second", FindingRevision = "r2", Text = "Changed" };
		void Write(AgentPaneMessage row) =>
			store.Commit("provider", "/workspace", null, [row], new(new("provider", null, new AgentBlock { Id = "a", Title = row.Summary!, Finding = new() { Detail = row.Summary } }), new Dictionary<string, string>()));
		Write(first);
		Write(second);
		store = new AcpSessionStore(Database);
		Assert.Equal("First", store.ReadFindingRevision("provider", "/workspace", null, "a", "r1").Finding!.Detail);
		Assert.Equal("Second", store.ReadFindingRevision("provider", "/workspace", null, "a", "r2").Finding!.Detail);
		Assert.Throws<KeyNotFoundException>(() => store.ReadFindingRevision("provider", "/other", null, "a", "r2"));
		Assert.Throws<KeyNotFoundException>(() => store.ReadFindingRevision("provider", "/workspace", "side", "a", "r2"));

		store.Replace("provider", "/workspace", [], [first]);
		Assert.Equal("First", Assert.Single(store.ReadBlocks("provider", "/workspace", [first])).Block.Title);
		Assert.Throws<KeyNotFoundException>(() => store.ReadFindingRevision("provider", "/workspace", null, "a", "r2"));
		Write(second with { FindingRevision = "r3", Summary = "Third" });
		Assert.Equal("Third", store.ReadFindingRevision("provider", "/workspace", null, "a", "r3").Finding!.Detail);
		store.ClearWorkspace("/workspace");
		Assert.Throws<KeyNotFoundException>(() => store.ReadFindingRevision("provider", "/workspace", null, "a", "r3"));
	}

	private static void WriteFinding(AcpSessionStore store, AgentBlock block, params AgentPaneMessage[] rows) =>
		store.Commit("provider", "/workspace", null, rows, new(new("provider", null, block), new Dictionary<string, string>()));

	[Fact]
	public void MigratingAnOriginalPinWithNoUpdateKeepsItsBodyWithoutInventingATime() {
		var store = new AcpSessionStore(Database);
		var pin = Message("item-completed", "") with { ItemId = "pin", BlockId = "a", ItemType = "block", Category = "finding", Summary = "First" };
		var block = new AgentBlock { Id = "a", Title = "First", Finding = new() { Detail = "Original body" } };
		WriteFinding(store, block, pin);

		store = UpgradeOlderJournal();
		var row = Assert.Single(store.ReadMessages("provider", "/workspace"));
		string key = Assert.IsType<string>(row.FindingRevision);
		Assert.Equal(pin with { FindingRevision = key }, row);
		Assert.Equal(block with { FindingRevision = key }, store.ReadFindingRevision("provider", "/workspace", null, "a", key));
	}

	[Fact]
	public void MigratingAnOlderJournalCapturesOnlyItsLastKnownEvidenceForRewind() {
		var store = new AcpSessionStore(Database);
		var pin = Message("item-completed", "") with { ItemId = "pin", BlockId = "a", ItemType = "block", Category = "finding", Summary = "First" };
		var change = pin with { ItemId = "again", ItemType = "findingUpdate", Summary = null, Text = "Included setup", CompletedAtMs = 250 };
		var kept = new AgentBlock { Id = "a", Title = "Measured setup", UpdatedAtMs = 250, Finding = new() { Detail = "Historic samples" } };
		WriteFinding(store, kept, pin, change);
		store = UpgradeOlderJournal();
		var history = store.ReadMessages("provider", "/workspace");
		Assert.Null(history[0].FindingRevision);
		Assert.Equal(250, history[1].CompletedAtMs);
		Assert.Null(history[1].SavedFinding);
		Assert.Equal(kept.Title, history[1].Summary);
		string key = Assert.IsType<string>(history[1].FindingRevision);
		Assert.Equal(kept.Finding, store.ReadFindingRevision("provider", "/workspace", null, "a", key).Finding);
		WriteFinding(store, kept with { Title = "Finally", FindingRevision = "new" }, change with { ItemId = "last", FindingRevision = "new" });
		store.Replace("provider", "/workspace", [], history);
		Assert.Equal(kept with { FindingRevision = key }, Assert.Single(store.ReadBlocks("provider", "/workspace", history)).Block);
		store.Replace("provider", "/workspace", [], [pin]);
		Assert.True(Assert.Single(store.ReadBlocks("provider", "/workspace", [pin])).Block.EvidenceUnavailable);
		Assert.Throws<KeyNotFoundException>(() => store.ReadFindingRevision("provider", "/workspace", null, "a", key));
	}

	[Theory]
	[InlineData(null, null, null)]
	[InlineData(null, 100L, null)]
	[InlineData("Same title", 100L, null)]
	[InlineData("Same title", 100L, 300L)]
	public void MigratingAnUnidentifiedCorrectionKeepsItsEvidenceSeparateUntilRewound(string? headline, long? started, long? completed) {
		var store = new AcpSessionStore(Database);
		var pin = Message("item-completed", "") with { ItemId = "pin", BlockId = "a", ItemType = "block", Category = "finding", Summary = "First" };
		var change = pin with { ItemId = "again", ItemType = "findingUpdate", Summary = headline, Text = "More detail", StartedAtMs = started, CompletedAtMs = completed };
		var saved = new AgentBlock { Id = "a", Title = "Same title", UpdatedAtMs = 250, Finding = new() { Detail = "Unattributed samples" } };
		WriteFinding(store, saved, pin, change);
		store = UpgradeOlderJournal();
		var history = store.ReadMessages("provider", "/workspace");
		var separate = Assert.IsType<AgentSavedFinding>(history[1].SavedFinding);
		Assert.Equal(saved.Title, separate.Title);
		Assert.Equal(change with { SavedFinding = separate }, history[1]);
		Assert.Equal(AgentBlockReferences.UnrecordedFinding(change), Assert.Single(store.ReadBlocks("provider", "/workspace", history)).Block);
		AgentBlock ReadSaved() => store.ReadFindingRevision("provider", "/workspace", null, "a", separate.Key);
		Assert.Equal(saved, ReadSaved());

		WriteFinding(store, saved with { Title = "Later", FindingRevision = "new" }, change with { ItemId = "last", FindingRevision = "new" });
		store.Replace("provider", "/workspace", [], history);
		store = new AcpSessionStore(Database);
		Assert.Equal(saved, ReadSaved());
		Assert.Equal(AgentBlockReferences.UnrecordedFinding(change), Assert.Single(store.ReadBlocks("provider", "/workspace", history)).Block);
		store.Replace("provider", "/workspace", [], [pin]);
		Assert.Throws<KeyNotFoundException>(() => ReadSaved());
	}

	[Theory]
	[InlineData("block", "First pin", "Second pin", 200L)]
	[InlineData("block", "First pin", "First pin", 200L)]
	[InlineData("block", "First pin", "Second pin", null)]
	[InlineData("findingUpdate", "Retained correction", "Discarded correction", 200L)]
	[InlineData("findingUpdate", "Same title", "Same title", 50L)]
	[InlineData("findingUpdate", "Same title", "Same title", 400L)]
	public void MigratingAnAlreadyRewoundJournalPreservesTheSurvivingHeadlineWithoutTheDiscardedBody(
		string itemType, string headline, string blockTitle, long? updated) {
		var store = new AcpSessionStore(Database);
		var pin = Message("item-completed", "") with { ItemId = "pin", BlockId = "a", ItemType = "block", Category = "finding", Summary = "First pin" };
		var last = pin with { ItemId = itemType, ItemType = itemType, Summary = headline, StartedAtMs = 100, CompletedAtMs = 300 };
		var rows = itemType == "block" ? new[] { last } : [pin, last];
		var discarded = new AgentBlock { Id = "a", Title = blockTitle, UpdatedAtMs = updated, Finding = new() { Detail = "Discarded evidence" } };
		WriteFinding(store, discarded, rows);

		store = UpgradeOlderJournal();
		var history = store.ReadMessages("provider", "/workspace");
		Assert.Equal(headline, history[^1].Summary);
		Assert.Null(history[^1].FindingRevision);
		Assert.Null(history[^1].SavedFinding);
		Assert.Equal(AgentBlockReferences.UnrecordedFinding(last), Assert.Single(store.ReadBlocks("provider", "/workspace", history)).Block);
	}

	private AcpSessionStore UpgradeOlderJournal() {
		using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Database, Pooling = false }.ToString());
		connection.Open();
		using var command = connection.CreateCommand();
		command.CommandText = "PRAGMA user_version = 1";
		command.ExecuteNonQuery();
		return new AcpSessionStore(Database);
	}

	[Fact]
	public void RewindBeforeALegacyCorrectionKeepsOnlyTheRecordedTitle() {
		var store = new AcpSessionStore(Database);
		var pin = Message("item-completed", "") with { ItemId = "pin", BlockId = "a", ItemType = "block", Category = "finding", Summary = "First" };
		var change = pin with { ItemId = "again", ItemType = "findingUpdate", Summary = null, Text = "New evidence" };
		store.Commit("provider", "/workspace", null, [pin, change], new(new("provider", null, new AgentBlock { Id = "a", Title = "Later", Finding = new() { Detail = "Later body" } }), new Dictionary<string, string>()));
		store.Replace("provider", "/workspace", [], [pin]);
		var block = Assert.Single(store.ReadBlocks("provider", "/workspace", [pin])).Block;
		Assert.Equal("First", block.Title);
		Assert.True(block.EvidenceUnavailable);
		Assert.Null(block.Finding!.Detail);
	}

	[Fact]
	public void BlocksLiveWhileTheirRowsDo() {
		var store = new AcpSessionStore(Database);
		var row = Message("item-completed", "") with { Text = null, TurnId = "1", ItemId = "tool:1", ItemType = "block", BlockId = "a" };
		var side = row with { ConversationId = "btw-1" };
		foreach (var (conversation, id) in new[] { ((string?)null, "a"), ("btw-1", "a"), (null, "gone") }) {
			var block = new AgentBlockState("provider", conversation, new AgentBlock { Id = id, Title = id });
			store.Commit("provider", "/workspace", null, [row with { ConversationId = conversation, BlockId = id }], new(block, new Dictionary<string, string>()));
		}

		var kept = store.ReadBlocks("provider", "/workspace", [row, side]);
		Assert.Equal([(null, "a"), ("btw-1", "a")], kept.Select(block => (block.ConversationId, block.Block.Id)).Order());
		Assert.Equal(2, store.ReadBlocks("provider", "/workspace", [row, side]).Count);
		store.Replace("provider", "/workspace", [], [row]);
		Assert.Single(store.ReadBlocks("provider", "/workspace", [row, side]));
		store.ClearWorkspace("/workspace");
		Assert.Empty(store.ReadBlocks("provider", "/workspace", [row, side]));
	}

	[Fact]
	public void AWalkthroughKeepsOnlyTheCopiesItNames() {
		var store = new AcpSessionStore(Database);
		var row = Message("item-completed", "") with { Text = null, TurnId = "1", ItemId = "tool:1", ItemType = "block", BlockId = "w" };
		AgentBlockState Walkthrough(string before, string? after, string source) => new("provider", null, new AgentBlock {
			Id = "w",
			Title = "w",
			Walkthrough = new AgentWalkthrough {
				Root = "/workspace",
				Problem = "p",
				Gist = "g",
				Files = [new AgentWalkthroughFile { Path = "a.cs", Before = before, After = after }],
				Stops = [new AgentWalkthroughStop { Id = "s", Name = "s", Title = "s", Lead = "l", Code = [new AgentWalkthroughCode { Path = "a.cs", From = 1, To = 1, Source = source }] }],
			},
		});
		void Save(AgentBlockState block, IReadOnlyDictionary<string, string> sources) =>
			store.Commit("provider", "/workspace", null, [row], new(block, sources));
		string Read(string hash) => store.ReadBlockSource("provider", "/workspace", null, "w", hash);

		Save(Walkthrough("h1", null, "h1"), new Dictionary<string, string> { ["h1"] = "one", ["stray"] = "x" });
		Assert.Equal("one", Read("h1"));
		Assert.Throws<KeyNotFoundException>(() => Read("stray"));
		Save(Walkthrough("h1", "h2", "h2"), new Dictionary<string, string> { ["h2"] = "two" });
		Assert.Equal(("one", "two"), (Read("h1"), Read("h2")));
		Save(Walkthrough("h2", "h2", "h2"), new Dictionary<string, string>());
		Assert.Throws<KeyNotFoundException>(() => Read("h1"));

		store.Replace("provider", "/workspace", [], []);
		Assert.Throws<KeyNotFoundException>(() => Read("h2"));
		Save(Walkthrough("h1", null, "h1"), new Dictionary<string, string> { ["h1"] = "one" });
		store.Commit("provider", "/workspace", null, [row with { Type = "item-retracted" }], null);
		Assert.Throws<KeyNotFoundException>(() => Read("h1"));
		Save(Walkthrough("h1", null, "h1"), new Dictionary<string, string> { ["h1"] = "one" });
		store.ClearWorkspace("/workspace");
		Assert.Throws<KeyNotFoundException>(() => Read("h1"));
		Assert.Empty(store.ReadBlocks("provider", "/workspace", [row]));
	}

	[Fact]
	public void ReopenPreservesExactConversationsAndDisplayOrderAndClearIsScoped() {
		var store = new AcpSessionStore(Database);
		var primary = State("", "primary-id", 4);
		var side = State("btw-1", "fork-id", 2) with {
			AnchorTurnNumber = 3,
			InitialPrompt = "why?",
			GuidanceSent = true,
			PlanTurns = new Dictionary<string, string> { ["plan"] = "1" },
		};
		var first = Message("user-message", "<context>literal user XML</context>");
		var second = Message("agent-message-delta", "side answer") with { ConversationId = "btw-1", ThreadId = "fork-id" };
		store.Save("provider", "/workspace", primary, [first]);
		store.Save("provider", "/workspace", side, [second]);
		store.Save("other-provider", "/workspace", primary, [first]);
		store.Save("provider", "/another-workspace", primary, [first]);

		var reloaded = new AcpSessionStore(Database);
		Assert.Equal("primary-id", reloaded.Resolve("provider", "/workspace"));
		Assert.Equal(4, reloaded.ResolveTurnNumber("provider", "/workspace"));
		var savedSide = Assert.Single(reloaded.ReadConversations("provider", "/workspace"), state => state.ConversationId == "btw-1");
		Assert.Equal("fork-id", savedSide.SessionId);
		Assert.Equal(2, savedSide.TurnNumber);
		Assert.Equal(3, savedSide.AnchorTurnNumber);
		Assert.True(savedSide.GuidanceSent);
		Assert.Equal("1", savedSide.PlanTurns["plan"]);
		Assert.Equal(new[] { first, second }, reloaded.ReadMessages("provider", "/workspace"));

		reloaded.Replace("provider", "/workspace", [], []);
		Assert.Empty(store.ReadConversations("provider", "/workspace"));
		Assert.Empty(store.ReadMessages("provider", "/workspace"));
		Assert.Single(store.ReadMessages("other-provider", "/workspace"));
		store.ClearWorkspace("/workspace");
		Assert.Empty(reloaded.ReadMessages("other-provider", "/workspace"));
		Assert.Empty(reloaded.ReadConversations("other-provider", "/workspace"));
		Assert.Single(reloaded.ReadMessages("provider", "/another-workspace"));
	}

	[Fact]
	public void ReplaceSwapsOneOwnersConversationsAndHistoryTogether() {
		var store = new AcpSessionStore(Database);
		var kept = Message("agent-message-delta", "kept") with { MessageId = "msg-1" };
		store.Save("provider", "/workspace", State("", "old-id", 3), [Message("user-message", "old")]);
		store.Save("provider", "/workspace", State("btw-1", "fork-id", 1), []);
		store.Save("other-provider", "/workspace", State("", "other-id", 2), [Message("user-message", "other")]);

		store.Replace("provider", "/workspace", [State("", "rewound-id", 1)], [kept]);

		var reloaded = new AcpSessionStore(Database);
		var primary = Assert.Single(reloaded.ReadConversations("provider", "/workspace"));
		Assert.Equal(("rewound-id", 1L), (primary.SessionId, primary.TurnNumber));
		Assert.Equal("msg-1", Assert.Single(reloaded.ReadMessages("provider", "/workspace")).MessageId);
		Assert.Equal("other-id", reloaded.Resolve("other-provider", "/workspace"));
		Assert.Single(reloaded.ReadMessages("other-provider", "/workspace"));
	}

	[Fact]
	public void AppendJournalsDisplayEventsWithoutAConversationRow() {
		var store = new AcpSessionStore(Database);
		store.Save("provider", "/workspace", State("", "primary-id", 1), [Message("user-message", "first")]);
		var nested = Message("agent-message-delta", "subagent") with { ConversationId = "sub-1", CompletedAtMs = 7 };

		store.Append("provider", "/workspace", [nested]);

		var reloaded = new AcpSessionStore(Database);
		Assert.Equal("primary-id", Assert.Single(reloaded.ReadConversations("provider", "/workspace")).SessionId);
		Assert.Equal(nested, reloaded.ReadMessages("provider", "/workspace")[^1]);
	}

	[Fact]
	public void ForgetDeletesOneOwnedConversationAndKeepsItsDisplay() {
		var store = new AcpSessionStore(Database);
		var owner = new Weavie.Core.Agents.AgentConversationKey("r-1", "review");
		store.Save("provider", "/workspace", State("", "primary-id", 1), []);
		store.Save("provider", "/workspace", State("kept", "kept-id", 2) with { Owner = owner }, [Message("user-message", "review")]);

		Assert.Equal(owner, new AcpSessionStore(Database).ReadConversations("provider", "/workspace").Single(state => state.ConversationId == "kept").Owner);
		store.Forget("provider", "/workspace", "kept");

		var reloaded = new AcpSessionStore(Database);
		Assert.Equal("primary-id", Assert.Single(reloaded.ReadConversations("provider", "/workspace")).SessionId);
		Assert.Equal("review", Assert.Single(reloaded.ReadMessages("provider", "/workspace")).Text);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void ReopenPreservesInputQuestionsWithOrWithoutConstraints(bool constrained) {
		var question = new AgentInputQuestion {
			Id = "answer",
			Header = "Answer",
			Question = "What should we use?",
			AllowsOther = true,
			Kind = "string",
			Required = true,
			InitialValues = [],
			Options = [],
			Format = constrained ? "email" : null,
			Minimum = constrained ? 1 : null,
			Maximum = constrained ? 10 : null,
			MinimumLength = constrained ? 2 : null,
			MaximumLength = constrained ? 20 : null,
			Pattern = constrained ? "@" : null,
		};
		var message = Message("input-request", "") with { Questions = [question] };
		new AcpSessionStore(Database).Save("provider", "/workspace", State("", "primary-id", 1), [message]);

		var saved = Assert.Single(new AcpSessionStore(Database).ReadMessages("provider", "/workspace"));
		var restored = Assert.Single(saved.Questions!);
		Assert.Equal(question with { InitialValues = restored.InitialValues, Options = restored.Options }, restored);
		Assert.Empty(restored.InitialValues);
		Assert.Empty(restored.Options);
	}

	[Fact]
	public void FailedDisplayWriteRollsBackContinuationStateAndEarlierEventsInTheTransaction() {
		var store = new AcpSessionStore(Database);
		store.Save("provider", "/workspace", State("", "primary-id", 1), [Message("user-message", "saved")]);
		using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Database, Pooling = false }.ToString())) {
			connection.Open();
			using var command = connection.CreateCommand();
			command.CommandText = "CREATE TRIGGER reject_event BEFORE INSERT ON pane_events WHEN json_extract(NEW.message, '$.Text') = 'rejected' BEGIN SELECT RAISE(ABORT, 'test failure'); END";
			command.ExecuteNonQuery();
		}
		Assert.Throws<AcpSessionStoreException>(() => store.Save("provider", "/workspace", State("", "primary-id", 2), [
			Message("user-message", "uncommitted"), Message("agent-message-delta", "rejected"),
		]));

		var reloaded = new AcpSessionStore(Database);
		Assert.Equal(1, reloaded.ResolveTurnNumber("provider", "/workspace"));
		Assert.Equal("saved", Assert.Single(reloaded.ReadMessages("provider", "/workspace")).Text);
	}

	[Fact]
	public void APromptKeepsItsOriginAndARowSavedWithASenderLosesIt() {
		var store = new AcpSessionStore(Database);
		var session = new AgentTurnOrigin.Session("feat/other", "Other");
		store.Save("provider", "/workspace", State("", "primary-id", 1), [
			Message("user-message", "ping") with { Origin = session },
			Message("user-message", "red") with { Origin = new AgentTurnOrigin.Script(["ci", "deploy"]) },
		]);
		using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Database, Pooling = false }.ToString())) {
			connection.Open();
			using var command = connection.CreateCommand();
			command.CommandText = """
				INSERT INTO pane_events (owner, message) SELECT owner,
					'{"Type":"user-message","ProviderId":"provider","Text":"old","Sender":{"Id":"feat/other","Title":"Other"}}' FROM pane_events LIMIT 1;
				PRAGMA user_version = 0;
				""";
			command.ExecuteNonQuery();
		}

		var read = new AcpSessionStore(Database).ReadMessages("provider", "/workspace");

		Assert.Equal(["ping", "red", "old"], read.Select(message => message.Text));
		Assert.Equal((session, null), (read[0].Origin, read[2].Origin));
		Assert.Equal(["ci", "deploy"], Assert.IsType<AgentTurnOrigin.Script>(read[1].Origin).Names);
	}

	[Fact]
	public void AStoreAlreadyMigratedIsLeftAsItIs() {
		new AcpSessionStore(Database).Save("provider", "/workspace", State("", "primary-id", 1), [Message("user-message", "ping")]);
		using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Database, Pooling = false }.ToString());
		connection.Open();
		using (var insert = connection.CreateCommand()) {
			insert.CommandText = """
				INSERT INTO pane_events (owner, message) VALUES ('unread', '{"Type":"user-message","Text":"kept","Sender":{"Id":"x","Title":"X"}}');
				""";
			insert.ExecuteNonQuery();
		}

		new AcpSessionStore(Database).ReadMessages("provider", "/workspace");

		using var read = connection.CreateCommand();
		read.CommandText = "SELECT count(*) FROM pane_events WHERE message LIKE '%\"Sender\":%'; PRAGMA user_version;";
		using var reader = read.ExecuteReader();
		Assert.True(reader.Read());
		Assert.Equal(1L, reader.GetInt64(0));
		Assert.True(reader.NextResult() && reader.Read());
		Assert.Equal(2L, reader.GetInt64(0));
	}

	[Fact]
	public void CorruptDatabaseFailsWithoutReplacingTheOriginal() {
		Directory.CreateDirectory(_directory);
		File.WriteAllText(Database, "corrupt database");
		var store = new AcpSessionStore(Database);
		var error = Assert.Throws<AcpSessionStoreException>(() => store.ReadMessages("provider", "/workspace"));
		Assert.Contains(Database, error.Message, StringComparison.Ordinal);
		Assert.Equal("corrupt database", File.ReadAllText(Database));
	}

	private static AcpConversationState State(string id, string providerId, long turn) => new() {
		ConversationId = id,
		SessionId = providerId,
		TurnNumber = turn,
		AnchorTurnNumber = 0,
		InitialPrompt = "",
		GuidanceSent = false,
		PlanTurns = new Dictionary<string, string>(),
		Failed = false,
	};

	private static AgentPaneMessage Message(string type, string text) => new() {
		Type = type,
		ProviderId = "provider",
		ThreadId = "primary-id",
		Text = text,
	};

	public void Dispose() {
		if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
	}
}
