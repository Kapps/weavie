using System.Text.Json;
using Weavie.Core.FileSystem;

namespace Weavie.Core.Changes;

/// <summary>
/// Builds the feature payloads for the inline turn-review feed.
/// </summary>
public static class ChangeMessages {
	/// <summary>
	/// One change to the review: the per-turn change list (each changed file with its added/removed/pending counts
	/// and the 1-based line of its first change) and the diffs of the paths the change touched, so the page applies
	/// it whole. A diff is the revisions of its (accepted anchor, review baseline, current) triple: review baseline →
	/// current is the bright pending band, accepted anchor → review baseline the faded accepted band. The page
	/// fetches the two baseline texts by revision through <see cref="SessionChangeTracker.ReviewText"/>; current is
	/// the file itself. An absent file has a null revision.
	/// </summary>
	/// <param name="tracker">The session change tracker whose turn changes are listed.</param>
	/// <param name="label">The review label ("PR #12", "vs main"), or an empty string for a plain post-turn review.</param>
	/// <param name="diffPaths">The paths whose diffs changed; one with no turn sends none.</param>
	public static string TurnChanges(SessionChangeTracker tracker, string label, IEnumerable<string> diffPaths) {
		ArgumentNullException.ThrowIfNull(tracker);
		ArgumentNullException.ThrowIfNull(label);
		ArgumentNullException.ThrowIfNull(diffPaths);
		var files = tracker.TurnChangeSummaries().Select(summary => new TurnChangeWire(
			summary.Change.Path,
			Path.GetFileName(summary.Change.Path),
			summary.Added,
			summary.Removed,
			summary.Line,
			summary.PendingLines,
			summary.Change.CurrentExists));
		var diffs = diffPaths.Distinct(PathIdentity.Comparer).Select(tracker.GetTurn).OfType<FileChange>().Select(change => new TurnDiffWire(
			change.Path,
			Path.GetFileName(change.Path),
			TextRevision.Of(change.AcceptedBaselineText, change.AcceptedBaselineExists),
			TextRevision.Of(change.BaselineText, change.BaselineExists),
			TextRevision.Of(change.CurrentText, change.CurrentExists),
			change.Rejected));
		return JsonSerializer.Serialize(new TurnChangesWire(label, [.. files], [.. diffs]), PageJson.Default.TurnChangesWire);
	}

	/// <summary>A turn boundary: the page clears all inline turn markers (the prior turn is implicitly accepted).</summary>
	public static string TurnReset() => "{}";

	/// <summary>
	/// The review undo/redo availability, so the page enables the toolbar's Undo/Redo buttons and lets the
	/// type-split undo chords decline (fall through) when there's nothing of that kind to undo.
	/// </summary>
	public static string ReviewHistory(SessionChangeTracker tracker) {
		ArgumentNullException.ThrowIfNull(tracker);
		return JsonSerializer.Serialize(
			new ReviewHistoryWire(tracker.CanUndo, tracker.CanUndoKeep, tracker.CanUndoRevert, tracker.CanRedo),
			PageJson.Default.ReviewHistoryWire);
	}
}

internal sealed record TurnChangesWire(string Label, IReadOnlyList<TurnChangeWire> Files, IReadOnlyList<TurnDiffWire> Diffs);

internal sealed record TurnChangeWire(string Path, string Name, int Added, int Removed, int Line, int PendingLines, bool CurrentExists);

internal sealed record TurnDiffWire(
	string Path,
	string Name,
	string? AcceptedBaselineRevision,
	string? BaselineRevision,
	string? Revision,
	IReadOnlyList<RejectedChange> Rejected);

internal sealed record ReviewHistoryWire(bool CanUndo, bool CanUndoKeep, bool CanUndoRevert, bool CanRedo);
