using Weavie.Core.Changes;
using Weavie.Core.FileActivity;
using Weavie.Core.FileSystem;
using Weavie.Core.Review;
using Weavie.Core.Review.Chapters;
using Xunit;

namespace Weavie.Core.Tests;

/// <summary>A session keeps one chapter plan, for the review source it was made for; see docs/specs/review-chapters.md.</summary>
public sealed class SessionChangeTrackerChaptersTests {
	private static readonly string Root = Path.GetFullPath("/w");
	private static readonly string File = Path.Combine(Root, "review.txt");
	private static readonly string Other = Path.Combine(Root, "other.txt");
	private static readonly ReviewContext Review = new(101, "#101", "base", new("github.com", "test", "repo"), Root, "base", "topic");
	private static readonly ReviewContext Elsewhere = Review with { PrNumber = 202, Label = "#202" };
	private static readonly ChapterPlan Plan = new([new(1, "Only", "Read this first.", [new("Idea", "An idea.", 0)], [File])]);
	private readonly InMemoryFileSystem _files = new();
	private readonly MemoryReviewPersistence _persistence = new();

	private SessionChangeTracker Tracker() =>
		new(_files, NoopFileActivitySink.Instance, Root, path => Path.GetDirectoryName(path) == Root, SessionChangeTracker.NothingIgnored, _persistence);

	private SessionChangeTracker Reviewing(ReviewContext review) {
		_files.WriteAllText(File, "new\n");
		var tracker = Tracker();
		tracker.StartReview(review, ReviewTestChanges.Seed(_files, File, "old\n"));
		return tracker;
	}

	[Fact]
	public void AReviewWithNoOrderOrPlan_HasNoChapters() {
		Assert.Null(Reviewing(Review).Chapters);
		Assert.Null(Tracker().Chapters);
	}

	[Fact]
	public void OrderAndPlan_AreStoredForTheOpenReview_AndRefusedForAnother() {
		var tracker = Reviewing(Review);
		int changed = 0;
		tracker.ChaptersChanged += () => changed++;

		Assert.True(tracker.SetReviewOrder(Review, ReviewOrder.Chapters));
		Assert.True(tracker.SetChapterPlan(Review with { MergeBase = "moved" }, Plan));
		Assert.False(tracker.SetChapterPlan(Elsewhere, Plan));
		Assert.False(tracker.SetReviewOrder(Elsewhere, ReviewOrder.Chapter));

		Assert.Equal(new ReviewChapters(Review, ReviewOrder.Chapters, Plan), tracker.Chapters);
		Assert.Equal(2, changed);
	}

	[Fact]
	public void ThePlanOutlivesAClose_AndReturnsWhenTheSameSourceOpensAgain() {
		var tracker = Reviewing(Review);
		tracker.SetReviewOrder(Review, ReviewOrder.Chapter);
		tracker.SetChapterPlan(Review, Plan);

		tracker.CloseReview();
		Assert.Null(tracker.Chapters);
		Assert.False(tracker.SetChapterPlan(Review, Plan));

		tracker.StartReview(Review with { MergeBase = "moved" }, ReviewTestChanges.Seed(_files, File, "old\n"));
		Assert.Equal(ReviewOrder.Chapter, tracker.Chapters!.Order);
		Assert.Same(Plan, tracker.Chapters.Plan);
	}

	[Fact]
	public void AReviewOfAnotherSource_ReplacesThePlan() {
		var tracker = Reviewing(Review);
		tracker.SetChapterPlan(Review, Plan);

		tracker.StartReview(Elsewhere, ReviewTestChanges.Seed(_files, File, "old\n"));
		Assert.Null(tracker.Chapters);

		tracker.StartReview(Review, ReviewTestChanges.Seed(_files, File, "old\n"));
		Assert.Null(tracker.Chapters);
	}

	[Fact]
	public void ChaptersSurviveARestart_OpenOrClosed() {
		var tracker = Reviewing(Review);
		tracker.SetReviewOrder(Review, ReviewOrder.Chapters);
		tracker.SetChapterPlan(Review, Plan);

		var restored = Tracker().Chapters!;
		Assert.Equal(ReviewOrder.Chapters, restored.Order);
		var chapter = Assert.Single(restored.Plan!.Chapters);
		Assert.Equal((1, "Only", "Read this first."), (chapter.Id, chapter.Title, chapter.Brief));
		Assert.Equal([File], chapter.Files);
		Assert.Equal(new ChapterConcept("Idea", "An idea.", 0), Assert.Single(chapter.Concepts));

		tracker.CloseReview();
		var reopened = Tracker();
		Assert.Null(reopened.Chapters);
		reopened.StartReview(Review, ReviewTestChanges.Seed(_files, File, "old\n"));
		Assert.Equal(ReviewOrder.Chapters, reopened.Chapters!.Order);
	}

	[Fact]
	public void ASavedPlanNamingAFileOutsideTheSession_IsAnInvalidCheckpoint() {
		var tracker = Reviewing(Review);
		tracker.SetChapterPlan(Review, new([new(1, "Outside", "", [], [Path.GetFullPath("/elsewhere/file.txt")])]));

		Assert.Throws<InvalidReviewCheckpointException>(() => Tracker());
	}

	[Fact]
	public void KeepFiles_KeepsSeveralFilesAsOneUndoStep() {
		_files.WriteAllText(Other, "new\n");
		var tracker = Reviewing(Review);
		tracker.JoinReview(Review, [new(Other, "old\n", true)]);

		tracker.KeepFiles([File, Other, Path.Combine(Root, "never.txt")]);
		Assert.All(tracker.TurnChanges(), change => Assert.Equal(change.CurrentText, change.BaselineText));

		tracker.UndoLast();
		Assert.All(tracker.TurnChanges(), change => Assert.Equal("old\n", change.BaselineText));
	}
}
