using System.Text.Json.Nodes;
using Weavie.Core.Agents;
using Weavie.Core.Changes;
using Weavie.Core.FileActivity;
using Weavie.Core.FileSystem;
using Xunit;

namespace Weavie.Core.Tests;

/// <summary>Durable decisions resume without rewriting files or stealing later edits.</summary>
public sealed class SessionChangeTrackerPersistenceTests {
	private static readonly string Root = Path.GetFullPath("/w");
	private static readonly string File = Path.Combine(Root, "review.txt");
	private static SessionChangeTracker Tracker(IFileSystem files, IReviewPersistence persistence) =>
		new(files, NoopFileActivitySink.Instance, Root, path => Path.GetDirectoryName(path) == Root, SessionChangeTracker.NothingIgnored, persistence);

	private static void Edit(SessionChangeTracker tracker, InMemoryFileSystem files, string content) {
		tracker.CaptureBaseline(File);
		files.WriteAllText(File, content);
		tracker.RecordChange(File);
	}

	[Fact]
	public void RemovedConversationPrompt_StaysRemovedAfterRestart() {
		var files = new InMemoryFileSystem();
		var persistence = new MemoryReviewPersistence();
		var tracker = Tracker(files, persistence);
		tracker.Observe(new AgentConversationEvent("side", new AgentPromptSubmitted(null, "Side prompt")));
		Edit(tracker, files, "proposal\n");
		Assert.True(persistence.Read().ContainsKey("prompt:side"));

		tracker.Observe(new AgentConversationRemoved("side"));
		Assert.False(persistence.Read().ContainsKey("prompt:side"));
		Tracker(files, persistence).KeepFiles([File]);
		Assert.False(persistence.Read().ContainsKey("prompt:side"));
	}

	[Fact]
	public void Restart_ResumesKeptRejectedAndAccumulatedPendingChanges() {
		var files = new InMemoryFileSystem();
		var persistence = new MemoryReviewPersistence();
		files.WriteAllText(File, "a\nspace1\nb\nspace2\nc\nspace3\nd\n");
		var tracker = Tracker(files, persistence);
		Edit(tracker, files, "A\nspace1\nB\nspace2\nC\nspace3\nd\n");
		Assert.True(tracker.KeepHunk(File, new(1, 2), new(1, 2), "A"));
		Assert.Equal(RevertHunkOutcome.Reverted, tracker.RevertHunk(File, new(3, 4), new(3, 4), "B"));
		tracker.Observe(new AgentPromptSubmitted(null, "Add D"));
		Edit(tracker, files, "A\nspace1\nb\nspace2\nC\nspace3\nD\n");

		var resumed = Tracker(files, persistence);
		var change = Assert.Single(resumed.TurnChanges());
		Assert.Equal("a\nspace1\nb\nspace2\nc\nspace3\nd\n", change.AcceptedBaselineText);
		Assert.Equal("A\nspace1\nb\nspace2\nc\nspace3\nd\n", change.BaselineText);
		Assert.Equal("A\nspace1\nb\nspace2\nC\nspace3\nD\n", change.CurrentText);
		Assert.True(resumed.CanUndoKeep);
		Assert.True(resumed.CanUndoRevert);
		Assert.True(resumed.UndoLastRevert().Acted);
		Assert.Equal("A\nspace1\nB\nspace2\nC\nspace3\nD\n", files.ReadAllText(File));
		Assert.True(resumed.UndoLastKeep().Acted);
		Assert.Equal(change.AcceptedBaselineText, resumed.GetTurn(File)!.BaselineText);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void UndoRejection_TransportsAcrossUnrelatedSameFileEdits_AndPersistsRedo(bool restart) {
		var files = new InMemoryFileSystem();
		var persistence = new MemoryReviewPersistence();
		files.WriteAllText(File, "top\nold\nbottom\n");
		var tracker = Tracker(files, persistence);
		Edit(tracker, files, "top\nproposal\nbottom\n");
		Assert.Equal(RevertHunkOutcome.Reverted, tracker.RevertHunk(File, new(2, 3), new(2, 3), "proposal"));
		files.WriteAllText(File, "user prefix\ntop\nold\nuser footer\n");
		if (restart) tracker = Tracker(files, persistence);
		Assert.Equal("user prefix\ntop\nold\nuser footer\n", files.ReadAllText(File));

		Assert.True(tracker.UndoLastRevert().Acted);
		Assert.Equal("user prefix\ntop\nproposal\nuser footer\n", files.ReadAllText(File));
		tracker = Tracker(files, persistence);
		Assert.True(tracker.CanRedo);
		Assert.True(tracker.Redo().Acted);
		Assert.Equal("user prefix\ntop\nold\nuser footer\n", files.ReadAllText(File));
	}

	[Fact]
	public void LaterAgentEditToKeptRegion_IsANewPendingProposalAfterRestart() {
		var files = new InMemoryFileSystem();
		var persistence = new MemoryReviewPersistence();
		files.WriteAllText(File, "original\n");
		var tracker = Tracker(files, persistence);
		Edit(tracker, files, "kept proposal\n");
		tracker.KeepFiles([File]);
		tracker.Observe(new AgentPromptSubmitted(null, "Revise that proposal"));
		Edit(tracker, files, "new proposal\n");

		var resumed = Tracker(files, persistence);
		var change = Assert.Single(resumed.TurnChanges());
		Assert.Equal("kept proposal\n", change.AcceptedBaselineText);
		Assert.Equal("kept proposal\n", change.BaselineText);
		Assert.Equal("new proposal\n", change.CurrentText);
		Assert.False(resumed.CanUndoKeep);
		Assert.Equal("new proposal\n", files.ReadAllText(File));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void Restart_OverlappingEditBlocksUndo_WithoutOverwritingUserText(bool keep) {
		var files = new InMemoryFileSystem();
		var persistence = new MemoryReviewPersistence();
		files.WriteAllText(File, "top\nold\nbottom\n");
		var tracker = Tracker(files, persistence);
		Edit(tracker, files, "top\nproposal\nbottom\n");
		ReviewTestChanges.AddPendingFile(tracker, files, Path.Combine(Root, "pending.txt"));
		if (keep) Assert.True(tracker.KeepHunk(File, new(2, 3), new(2, 3), "proposal"));
		else Assert.Equal(RevertHunkOutcome.Reverted, tracker.RevertHunk(File, new(2, 3), new(2, 3), "proposal"));
		files.WriteAllText(File, "top\nuser replacement\nbottom\n");

		var resumed = Tracker(files, persistence);
		var result = resumed.UndoLast();
		Assert.False(result.Acted);
		Assert.True(result.WasBlocked);
		Assert.Equal("top\nuser replacement\nbottom\n", files.ReadAllText(File));
		Assert.True(Tracker(files, persistence).UndoLast().WasBlocked);
	}

	[Theory]
	[InlineData("new proposal\n")]
	[InlineData("first\r\nsecond\r\n")]
	public void Restart_RejectedCreatedFile_RemainsAbsentUntilUndo_AndCanBeRejectedAgain(string content) {
		var files = new InMemoryFileSystem();
		var persistence = new MemoryReviewPersistence();
		var tracker = Tracker(files, persistence);
		Edit(tracker, files, content);
		Assert.Equal(RevertHunkOutcome.Deleted, tracker.RevertFile(File));

		tracker = Tracker(files, persistence);
		Assert.False(files.FileExists(File));
		Assert.True(tracker.CanUndoRevert);
		Assert.True(tracker.UndoLastRevert().Acted);
		Assert.Equal(content, files.ReadAllText(File));
		Assert.True(Tracker(files, persistence).Redo().Acted);
		Assert.False(files.FileExists(File));
	}

	[Fact]
	public void Restart_RecreatedRejectedFile_IsNotOverwrittenByUndo() {
		var files = new InMemoryFileSystem();
		var persistence = new MemoryReviewPersistence();
		var tracker = Tracker(files, persistence);
		Edit(tracker, files, "new proposal\n");
		Assert.Equal(RevertHunkOutcome.Deleted, tracker.RevertFile(File));
		files.WriteAllText(File, "user created this instead\n");

		var result = Tracker(files, persistence).UndoLastRevert();
		Assert.False(result.Acted);
		Assert.True(result.WasBlocked);
		Assert.Equal("user created this instead\n", files.ReadAllText(File));
	}

	[Fact]
	public void LargeFileWithManyAgentHunks_StoresEachTextAndPromptOnce() {
		var files = new InMemoryFileSystem();
		var persistence = new MemoryReviewPersistence();
		string original = string.Join("\n", Enumerable.Range(0, 100_000).Select(i => $"generated {i}"));
		string generated = string.Join("\n", Enumerable.Range(0, 100_000).Select(i => i % 10 == 0 ? $"regenerated {i}" : $"generated {i}"));
		files.WriteAllText(File, original);
		var tracker = Tracker(files, persistence);
		string prompt = new('p', 1_000);
		tracker.Observe(new AgentPromptSubmitted(null, prompt));
		Edit(tracker, files, generated);

		var records = persistence.Read();
		Assert.Equal([original, generated], records.Where(pair => pair.Key.StartsWith("text:", StringComparison.Ordinal))
			.Select(pair => pair.Value).Order(StringComparer.Ordinal));
		string file = records.Single(pair => pair.Key.StartsWith("file:", StringComparison.Ordinal)).Value;
		Assert.Single(System.Text.RegularExpressions.Regex.Matches(file, prompt));
		var change = Assert.Single(Tracker(files, persistence).TurnChanges());
		Assert.Equal(original, change.BaselineText);
		Assert.Equal(generated, change.CurrentText);
	}

	[Fact]
	public void HugeFileWithScatteredEdits_RestoresAndClosesReview() {
		var files = new InMemoryFileSystem();
		var persistence = new MemoryReviewPersistence();
		string[] lines = [.. Enumerable.Range(0, 300_000).Select(i => $"field{i}: String")];
		files.WriteAllText(File, string.Join("\n", lines));
		var tracker = Tracker(files, persistence);
		lines[3] = "agent top";
		lines[^3] = "agent bottom";
		Edit(tracker, files, string.Join("\n", lines));
		lines[150_000] = "user middle";
		files.WriteAllText(File, string.Join("\n", lines));

		var resumed = Tracker(files, persistence);
		resumed.RecordHandEdit(File, files.ReadAllText(File));
		resumed.CloseReview();

		Assert.Empty(Tracker(files, persistence).TurnChanges());
	}

	[Fact]
	public void ReconciliationFailure_PreservesTheValidReviewAndPropagatesTheOriginalError() {
		var files = new InMemoryFileSystem();
		var persistence = new MemoryReviewPersistence();
		Edit(Tracker(files, persistence), files, "proposal");
		var saved = persistence.Read();
		var failure = new ArgumentException("Could not inspect the working file");
		Assert.Same(failure, Assert.Throws<ArgumentException>(() => Tracker(new UnreadableFileSystem(failure), persistence)));
		Assert.Equal(saved, persistence.Read());
	}

	[Fact]
	public void Restart_IdentifiesUnreferencedTextAndPreservesTheReview() {
		var files = new InMemoryFileSystem();
		var persistence = new MemoryReviewPersistence();
		files.WriteAllText(File, "original");
		Edit(Tracker(files, persistence), files, "proposal");
		persistence.Save(new Dictionary<string, string?> { ["text:unused"] = "unused baseline" });
		var saved = persistence.Read();

		Assert.Contains("unreferenced saved text", Assert.Throws<InvalidReviewCheckpointException>(() => Tracker(files, persistence)).Message);
		Assert.Equal("proposal", files.ReadAllText(File));
		Assert.Equal(saved, persistence.Read());
	}

	[Fact]
	public void MissingReferencedText_ReportsTheFileAndPreservesEveryRecord() {
		var files = new InMemoryFileSystem();
		var persistence = new MemoryReviewPersistence();
		Edit(Tracker(files, persistence), files, "proposal");
		var missing = persistence.Read().Single(row => row.Key.StartsWith("text:", StringComparison.Ordinal) && row.Value == "proposal");
		persistence.Save(new Dictionary<string, string?> { [missing.Key] = null, ["text:unused"] = "unused baseline" });
		var saved = persistence.Read();

		var error = Assert.Throws<InvalidReviewCheckpointException>(() => Tracker(files, persistence));
		Assert.Contains($"'{File}' is missing its saved text", error.Message);
		Assert.Equal(saved, persistence.Read());
		Assert.Equal("proposal", files.ReadAllText(File));
	}

	[Fact]
	public void InvalidCheckpoint_FailsWithoutChangingItsDocumentOrFiles() {
		var files = new InMemoryFileSystem();
		files.WriteAllText(File, "user text\n");
		var persistence = new MemoryReviewPersistence();
		persistence.Save(new Dictionary<string, string?> { ["metadata"] = "{invalid" });

		Assert.Throws<InvalidReviewCheckpointException>(() => Tracker(files, persistence));
		Assert.Equal("{invalid", persistence.Read()["metadata"]);
		Assert.Equal("user text\n", files.ReadAllText(File));
	}

	[Fact]
	public void TextBecomingBinary_DoesNotPoisonTheCheckpointOrAllowDestructiveUndo() {
		var files = new InMemoryFileSystem();
		var persistence = new MemoryReviewPersistence();
		files.WriteAllText(File, "old\n");
		var tracker = Tracker(files, persistence);
		Edit(tracker, files, "proposal\n");
		tracker.KeepFiles([File]);
		tracker.CaptureBaseline(File);
		byte[] binary = [0x50, 0x4b, 0x00, 0xff];
		files.WriteAllBytes(File, binary);
		tracker.RecordChange(File);

		var resumed = Tracker(files, persistence);
		Assert.False(resumed.UndoLast().Acted);
		Assert.Equal(binary, files.ReadAllBytes(File));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void OverlappingRevisionAndRejection_UndoAndRedoInOrder(bool restart) {
		var files = new InMemoryFileSystem();
		var persistence = new MemoryReviewPersistence();
		files.WriteAllText(File, "top\nbottom\n");
		var tracker = Tracker(files, persistence);
		Edit(tracker, files, "top\nproposal\nbottom\n");
		Assert.Equal(ReviseApplyOutcome.Applied, tracker.ApplyRevision(File, new(2, 3), "proposal", "revised"));
		Assert.Equal(RevertHunkOutcome.Reverted, tracker.RevertHunk(File, new(2, 2), new(2, 3), "revised"));
		if (restart) tracker = Tracker(files, persistence);

		Assert.True(tracker.UndoLast().Acted);
		Assert.Equal("top\nrevised\nbottom\n", files.ReadAllText(File));
		Assert.True(tracker.UndoLast().Acted);
		Assert.Equal("top\nproposal\nbottom\n", files.ReadAllText(File));
		Assert.True(tracker.Redo().Acted);
		Assert.Equal("top\nrevised\nbottom\n", files.ReadAllText(File));
		Assert.True(tracker.Redo().Acted);
		Assert.Equal("top\nbottom\n", files.ReadAllText(File));
	}

	[Fact]
	public void MalformedNestedOrigins_FailWithoutChangingTheDocumentOrFiles() {
		var files = new InMemoryFileSystem();
		var persistence = new MemoryReviewPersistence();
		files.WriteAllText(File, "old\n");
		var tracker = Tracker(files, persistence);
		Edit(tracker, files, "proposal\n");
		tracker.RevertFile(File);
		string key = persistence.Read().Keys.Single(key => key.StartsWith("history-patches:", StringComparison.Ordinal));
		var document = JsonNode.Parse(persistence.Read()[key])!;
		var patch = document["Patches"]!.AsArray().First(item => item!["BeforeOrigins"] is not null)!;
		patch["BeforeOrigins"]!["Lines"] = null;
		string corrupted = document.ToJsonString();
		persistence.Save(new Dictionary<string, string?> { [key] = corrupted });

		Assert.Throws<InvalidReviewCheckpointException>(() => Tracker(files, persistence));
		Assert.Equal(corrupted, persistence.Read()[key]);
		Assert.Equal("old\n", files.ReadAllText(File));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void RetryingFinalAcceptanceAfterSaveFailure_CheckpointsClosure(bool all) {
		var files = new InMemoryFileSystem();
		var persistence = new FailingPersistence();
		files.WriteAllText(File, "old\n");
		var tracker = Tracker(files, persistence);
		Edit(tracker, files, "proposal\n");
		persistence.Fail = true;
		void Keep() { if (all) tracker.CloseReview(); else tracker.KeepFiles([File]); }
		Assert.Throws<IOException>(Keep);
		Assert.Equal("old\n", Tracker(files, persistence).GetTurn(File)!.BaselineText);
		persistence.Fail = false;

		Keep();
		var resumed = Tracker(files, persistence);
		Assert.Null(resumed.GetTurn(File));
		Assert.Empty(resumed.TurnChanges());
		Assert.False(resumed.CanUndoKeep);
	}

	private sealed class FailingPersistence : IReviewPersistence {
		private readonly MemoryReviewPersistence _memory = new();
		public bool Fail { get; set; }
		public IReadOnlyDictionary<string, string> Read() => _memory.Read();
		public void Save(IReadOnlyDictionary<string, string?> changes) {
			if (Fail) throw new IOException("Test checkpoint denied");
			_memory.Save(changes);
		}
	}
}
