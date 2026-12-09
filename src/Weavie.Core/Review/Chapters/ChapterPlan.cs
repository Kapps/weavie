namespace Weavie.Core.Review.Chapters;

/// <summary>How a review's files are ordered. See docs/specs/review-chapters.md.</summary>
public enum ReviewOrder {
	/// <summary>By path.</summary>
	Files,

	/// <summary>Grouped into chapters, read in the plan's order.</summary>
	Chapters,

	/// <summary>The plan's order, one chapter on screen at a time.</summary>
	Chapter,
}

/// <summary>An idea a chapter builds on: its name, one sentence, and the earlier chapter that introduces it.</summary>
/// <param name="Name">A short name, or the identifier when it is one.</param>
/// <param name="What">One sentence explaining it.</param>
/// <param name="From">The <see cref="Chapter.Id"/> of the chapter that introduces it, or 0 for none.</param>
public sealed record ChapterConcept(string Name, string What, int From) {
	/// <summary>The saved identity of this row, shared with walkthroughs requested from it.</summary>
	public string Id { get; set; } = string.Empty;
}

/// <summary>One step of a review's reading order.</summary>
/// <param name="Id">Unique in its plan and never reused, so a concept's source survives chapters added around it.</param>
/// <param name="Title">What changed, as a short phrase.</param>
/// <param name="Brief">What to know before reading the chapter's diffs.</param>
/// <param name="Concepts">The ideas the chapter builds on.</param>
/// <param name="Files">Absolute paths in reading order.</param>
public sealed record Chapter(
	int Id, string Title, string Brief, IReadOnlyList<ChapterConcept> Concepts, IReadOnlyList<string> Files);

/// <summary>A review's reading order: every placed file in exactly one chapter.</summary>
/// <param name="Chapters">The chapters in reading order.</param>
public sealed record ChapterPlan(IReadOnlyList<Chapter> Chapters);

/// <summary>The reading order a session keeps for one review source, and the order that review shows.</summary>
/// <param name="Source">The review this belongs to.</param>
/// <param name="Order">The order the review shows.</param>
/// <param name="Plan">The plan, once one is made.</param>
public sealed record ReviewChapters(ReviewContext Source, ReviewOrder Order, ChapterPlan? Plan);
