using System.Text.Json;
using Weavie.Core.FileSystem;
using Weavie.Core.Review;
using Weavie.Core.Review.Chapters;

namespace Weavie.Core.Changes;

public sealed partial class SessionChangeTracker {
	private const string ChaptersKey = "chapters";
	private ReviewChapters? _chapters;
	private bool _chaptersDirty;

	/// <summary>
	/// The open review's order and plan, or null when it has none. A plan outlives its review's close and returns
	/// when the same source opens again. See docs/specs/review-chapters.md.
	/// </summary>
	public ReviewChapters? Chapters {
		get { lock (_gate) return _review is { } review && _chapters is { } held && held.Source.SameSource(review) ? held : null; }
	}

	/// <summary>Sets the order <paramref name="expected"/> shows; false when that review is no longer open.</summary>
	public bool SetReviewOrder(ReviewContext expected, ReviewOrder order) {
		ArgumentNullException.ThrowIfNull(expected);
		lock (_gate) return StoreChapters(expected, held => held with { Order = order });
	}

	/// <summary>Saves <paramref name="plan"/> for <paramref name="expected"/>; false when that review is no longer open.</summary>
	public bool SetChapterPlan(ReviewContext expected, ChapterPlan plan) {
		ArgumentNullException.ThrowIfNull(expected);
		ArgumentNullException.ThrowIfNull(plan);
		lock (_gate) {
			IdentifyConcepts(plan);
			return StoreChapters(expected, held => held with { Plan = plan });
		}
	}

	private static bool IdentifyConcepts(ChapterPlan plan) {
		bool changed = false;
		foreach (var concept in plan.Chapters.SelectMany(chapter => chapter.Concepts).Where(concept => concept.Id.Length == 0)) {
			concept.Id = Guid.NewGuid().ToString("N");
			changed = true;
		}
		return changed;
	}

	private bool StoreChapters(ReviewContext expected, Func<ReviewChapters, ReviewChapters> change) {
		if (_review is not { } review || !review.SameSource(expected)) return false;
		var held = _chapters is { } current && current.Source.SameSource(review) ? current : new(review, ReviewOrder.Files, null);
		var next = change(held);
		if (next == _chapters) return true;
		_chapters = next;
		_chaptersDirty = true;
		Checkpoint();
		return true;
	}

	// A review of another source replaces the plan; closing, or re-listing the same source, leaves it.
	private void ChaptersFollow(ReviewContext? review) {
		if (review is null || _chapters is not { } held || held.Source.SameSource(review)) return;
		_chapters = null;
		_chaptersDirty = true;
	}

	private void SaveChapters(Dictionary<string, string?> changes) {
		if (!_chaptersDirty) return;
		changes[ChaptersKey] = _chapters is null ? null : _json.Serialize(_chapters, _json.Types.ReviewChapters);
	}

	private ReviewChapters RestoreChapters(string record) {
		var chapters = _json.Deserialize(record, _json.Types.ReviewChapters);
		if (chapters.Source is null || !PathIdentity.Equals(chapters.Source.Worktree, _workspaceRoot) || !Enum.IsDefined(chapters.Order)
			|| chapters.Plan is { } plan && (plan.Chapters is null || plan.Chapters.Any(chapter => chapter is null
				|| chapter.Title is null || chapter.Brief is null || chapter.Concepts is null || chapter.Files is null
				|| chapter.Concepts.Any(concept => concept is null || concept.Id is null || concept.Name is null || concept.What is null)
				|| chapter.Files.Any(path => path is null || !Path.IsPathFullyQualified(path) || !_isInScope(path)))))
			throw new JsonException("Invalid review chapters.");
		return chapters;
	}
}
