using Weavie.Core.Changes;
using Weavie.Core.FileActivity;
using Weavie.Core.FileSystem;
using Xunit;

namespace Weavie.Core.Tests;

/// <summary>
/// The review navigator's per-file counts. Every editor save re-reads the whole turn's change list, so a file
/// whose text hasn't moved must not be diffed again — otherwise one save costs a diff of every file the agent
/// touched, on the thread the desktop hosts deliver keystrokes on.
/// </summary>
public sealed class TurnChangeSummaryTests {
	private readonly string _root = Path.Combine(Path.GetTempPath(), $"weavie-summary-{Guid.NewGuid():N}");
	private readonly InMemoryFileSystem _fileSystem = new();
	private readonly SessionChangeTracker _tracker;

	public TurnChangeSummaryTests() {
		_tracker = new SessionChangeTracker(_fileSystem, NoopFileActivitySink.Instance, _root, _ => true);
	}

	private string Change(string name, string baseline, string current) {
		string path = Path.Combine(_root, name);
		_fileSystem.WriteAllText(path, baseline);
		_tracker.CaptureBaseline(path);
		_fileSystem.WriteAllText(path, current);
		_tracker.RecordChange(path);
		return path;
	}

	private TurnChangeSummary SummaryFor(string path) =>
		_tracker.TurnChangeSummaries().Single(summary => summary.Change.Path == path);

	[Fact]
	public void CountsTheSpanFromTheAcceptedAnchorAndLandsOnTheFirstChange() {
		string path = Change("a.ts", "one\ntwo\nthree\n", "one\nTWO\nthree\nfour\n");

		var summary = SummaryFor(path);

		Assert.Equal(2, summary.Added);
		Assert.Equal(1, summary.Removed);
		Assert.Equal(2, summary.Line);
	}

	[Fact]
	public void RereadingAnUnchangedTurnDiffsNothingAgain() {
		string first = Change("a.ts", "one\n", "one\ntwo\n");
		string second = Change("b.ts", "three\n", "three\nfour\n");

		var before = _tracker.TurnChangeSummaries();
		var after = _tracker.TurnChangeSummaries();

		// Same instances back: nothing was recomputed for either file.
		Assert.Same(before.Single(s => s.Change.Path == first), after.Single(s => s.Change.Path == first));
		Assert.Same(before.Single(s => s.Change.Path == second), after.Single(s => s.Change.Path == second));
	}

	[Fact]
	public void SavingOneFileRediffsOnlyThatFile() {
		string saved = Change("a.ts", "one\n", "one\ntwo\n");
		string untouched = Change("b.ts", "three\n", "three\nfour\n");
		var before = _tracker.TurnChangeSummaries();

		_tracker.CaptureBaseline(saved);
		_fileSystem.WriteAllText(saved, "one\ntwo\nthree\n");
		_tracker.RecordChange(saved);
		var after = _tracker.TurnChangeSummaries();

		Assert.NotSame(before.Single(s => s.Change.Path == saved), after.Single(s => s.Change.Path == saved));
		Assert.Equal(2, after.Single(s => s.Change.Path == saved).Added);
		Assert.Same(before.Single(s => s.Change.Path == untouched), after.Single(s => s.Change.Path == untouched));
	}

	[Fact]
	public void ARejectedFileIsSummarizedAfreshWhenNewChangesArrive() {
		string path = Change("a.ts", "one\n", "one\ntwo\n");
		_ = _tracker.TurnChangeSummaries();

		Assert.Equal(RevertHunkOutcome.Reverted, _tracker.RevertFile(path));
		var rejected = Assert.Single(_tracker.TurnChangeSummaries());
		Assert.Equal(0, rejected.Added);
		Assert.Equal(0, rejected.Removed);
		Assert.Single(_tracker.GetTurn(path)!.Rejected);

		_tracker.CaptureBaseline(path);
		_fileSystem.WriteAllText(path, "one\nthree\nfour\n");
		_tracker.RecordChange(path);
		var summary = Assert.Single(_tracker.TurnChangeSummaries());
		Assert.NotSame(rejected, summary);
		Assert.Equal(2, summary.Added);
	}

	[Fact]
	public void PendingCountsOnlyTheLinesNotYetKept() {
		Change("open.ts", "x\n", "y\n"); // keeps the review open once a.ts is fully kept
		string path = Change("a.ts", "a\nb\nc\nd\n", "a\nB\nc\nD\n");
		Assert.Equal(4, SummaryFor(path).PendingLines);

		Assert.True(_tracker.KeepHunk(path, new LineRange(2, 3), new LineRange(2, 3), "B"));
		var partial = SummaryFor(path);
		Assert.Equal(4, partial.Added + partial.Removed);
		Assert.Equal(2, partial.PendingLines);

		_tracker.KeepFiles([path]);
		Assert.Equal(0, SummaryFor(path).PendingLines);
	}

	[Fact]
	public void AReEditAfterAKeepIsPendingAgain() {
		Change("open.ts", "x\n", "y\n");
		string path = Change("a.ts", "a\n", "A\n");
		_tracker.KeepFiles([path]);

		_tracker.CaptureBaseline(path);
		_fileSystem.WriteAllText(path, "A\nb\n");
		_tracker.RecordChange(path);

		var summary = SummaryFor(path);
		Assert.Equal(3, summary.Added + summary.Removed);
		Assert.Equal(1, summary.PendingLines);
	}

	[Fact]
	public void AFullyRevertedFileStaysListedWithNothingPending() {
		Change("open.ts", "x\n", "y\n");
		string path = Change("a.ts", "a\n", "a\nb\n");

		Assert.Equal(RevertHunkOutcome.Reverted, _tracker.RevertFile(path));

		Assert.Equal(0, SummaryFor(path).PendingLines);
	}
}
