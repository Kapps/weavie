using System.Text.Json;
using Weavie.Core.Changes;
using Weavie.Core.FileActivity;
using Weavie.Core.FileSystem;
using Weavie.Core.Review;
using Xunit;

namespace Weavie.Core.Tests;

/// <summary>Feature payloads for the inline turn-review feed.</summary>
public sealed class ChangeMessagesTests {
	private static readonly ReviewContext Review = new(0, "vs main", "abc123", null, "/w", "main", "topic");

	private static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement;

	[Fact]
	public void TurnChanges_ListsChangedFilesWithCountsAndFirstChangeLine() {
		var fileSystem = new InMemoryFileSystem();
		fileSystem.WriteAllText("/w/a.txt", "a\n");
		// CaptureBaseline/RecordChange are called directly here (not via Observe), so scope is moot; accept all.
		var tracker = new SessionChangeTracker(fileSystem, NoopFileActivitySink.Instance, "/w", _ => true);
		tracker.CaptureBaseline("/w/a.txt");
		fileSystem.WriteAllText("/w/a.txt", "a\nb\n");
		tracker.RecordChange("/w/a.txt");

		var root = Parse(ChangeMessages.TurnChanges(tracker, Review, ["/w/a.txt", "/w/a.txt", "/w/untracked.txt"]));

		Assert.Equal("vs main", root.GetProperty("label").GetString()); // names an armed PR/ref review; empty for a plain turn
		Assert.Equal("main", root.GetProperty("base").GetProperty("target").GetString());
		Assert.Equal("abc123", root.GetProperty("base").GetProperty("commit").GetString());
		var file = Assert.Single(root.GetProperty("files").EnumerateArray());
		Assert.Equal("/w/a.txt", file.GetProperty("path").GetString());
		Assert.Equal(1, file.GetProperty("added").GetInt32());
		Assert.Equal(0, file.GetProperty("removed").GetInt32());
		Assert.Equal(1, file.GetProperty("pendingLines").GetInt32());
		Assert.Equal(2, file.GetProperty("line").GetInt32()); // the appended line is the navigator's jump target
		Assert.True(file.GetProperty("currentExists").GetBoolean());

		// One diff per touched path that has a turn, as revisions: no text, however large the file.
		var diff = Assert.Single(root.GetProperty("diffs").EnumerateArray());
		Assert.Equal("/w/a.txt", diff.GetProperty("path").GetString());
		Assert.Equal("a.txt", diff.GetProperty("name").GetString());
		Assert.Equal(TextRevision.Of("a\n"), diff.GetProperty("acceptedBaselineRevision").GetString()); // faded band origin
		Assert.Equal(TextRevision.Of("a\n"), diff.GetProperty("baselineRevision").GetString()); // bright band origin
		Assert.Equal(TextRevision.Of("a\nb\n"), diff.GetProperty("revision").GetString());
		Assert.Empty(Parse(ChangeMessages.TurnChanges(tracker, Review, [])).GetProperty("diffs").EnumerateArray());
	}

	[Fact]
	public void TurnChanges_DiffOfAnAbsentBaseline_HasNoRevision() {
		var fileSystem = new InMemoryFileSystem();
		var tracker = new SessionChangeTracker(fileSystem, NoopFileActivitySink.Instance, "/w", _ => true);
		tracker.CaptureBaseline("/w/new.txt");
		fileSystem.WriteAllText("/w/new.txt", new string('x', 1024 * 1024));
		tracker.RecordChange("/w/new.txt");

		string message = ChangeMessages.TurnChanges(tracker, null, ["/w/new.txt"]);

		Assert.Equal(string.Empty, Parse(message).GetProperty("label").GetString());
		Assert.Equal(JsonValueKind.Null, Parse(message).GetProperty("base").ValueKind);

		// An absent baseline has no revision, so it can never compare equal to an existing empty file.
		var diff = Assert.Single(Parse(message).GetProperty("diffs").EnumerateArray());
		Assert.Equal(JsonValueKind.Null, diff.GetProperty("baselineRevision").ValueKind);
		Assert.True(message.Length < 1024);
	}

	[Fact]
	public void ReviewText_ServesBothBaselinesUntilSuperseded() {
		var fileSystem = new InMemoryFileSystem();
		fileSystem.WriteAllText("/w/a.txt", "a\nb\nc\nd\n");
		var tracker = new SessionChangeTracker(fileSystem, NoopFileActivitySink.Instance, "/w", _ => true);
		tracker.CaptureBaseline("/w/a.txt");
		fileSystem.WriteAllText("/w/a.txt", "a\nB\nc\nD\n");
		tracker.RecordChange("/w/a.txt");
		string anchor = TextRevision.Of("a\nb\nc\nd\n");
		Assert.Equal("a\nb\nc\nd\n", tracker.ReviewText("/w/a.txt", anchor));

		Assert.True(tracker.KeepHunk("/w/a.txt", new LineRange(2, 3), new LineRange(2, 3), "B"));
		string kept = TextRevision.Of("a\nB\nc\nd\n");
		Assert.Equal("a\nb\nc\nd\n", tracker.ReviewText("/w/a.txt", anchor));
		Assert.Equal("a\nB\nc\nd\n", tracker.ReviewText("/w/a.txt", kept));

		Assert.True(tracker.KeepHunk("/w/a.txt", new LineRange(4, 5), new LineRange(4, 5), "D"));
		Assert.Null(tracker.ReviewText("/w/a.txt", kept));
		Assert.Null(tracker.ReviewText("/w/other.txt", anchor));
	}

	[Fact]
	public void TurnReset_IsEmptyPayload() {
		var root = Parse(ChangeMessages.TurnReset());
		Assert.Empty(root.EnumerateObject());
	}
}
