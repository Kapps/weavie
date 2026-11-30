using Weavie.Core.Changes;
using Weavie.Core.FileActivity;
using Weavie.Core.FileSystem;
using Weavie.Core.Inference;
using Weavie.Core.Review;
using Weavie.Core.Review.Chapters;
using Weavie.TestSupport;
using Xunit;

namespace Weavie.Core.Tests.Review;

/// <summary>Making and placing a review's chapter plan; see docs/specs/review-chapters.md.</summary>
public sealed class ReviewChapterServiceTests {
	private static readonly string Root = Path.GetFullPath("/w");
	private static readonly string A = Path.Combine(Root, "a.txt");
	private static readonly string B = Path.Combine(Root, "b.txt");
	private static readonly string C = Path.Combine(Root, "c.txt");
	private static readonly ReviewContext Review = new(101, "#101", "base", new("github.com", "test", "repo"), Root, "base", "topic");
	private static readonly InferenceOwner Owner = InferenceOwner.OfSession(
		Root, "session-agent", new InferenceProviderProfile { Model = "opus", Effort = "", FastMode = InferenceFastMode.Inherit });
	private readonly InMemoryFileSystem _files = new();
	private readonly StubInference _inference = new();
	private readonly Surface _surface = new();
	private readonly SessionChangeTracker _changes;
	private readonly ReviewChapterService _service;

	public ReviewChapterServiceTests() {
		_changes = new(_files, NoopFileActivitySink.Instance, Root, path => Path.GetDirectoryName(path) == Root,
			SessionChangeTracker.NothingIgnored, new MemoryReviewPersistence());
		_service = new(_inference, _changes, _surface, TimeProvider.System);
		_surface.Service = _service;
		_files.WriteAllText(A, "new a\n");
		_files.WriteAllText(B, "new b\n");
		_changes.StartReview(Review, ReviewTestChanges.Seed(_files, A, "old a\n"), ReviewTestChanges.Seed(_files, B, "old b\n"));
		_changes.SetReviewOrder(Review, ReviewOrder.Chapters);
	}

	private static ChapterRequest Request() => new(Review, Owner, "Add things", "Why.", InferenceInvocationOrigin.UserInitiated);

	private static ChapterPlanAnswer Plan(params int[][] chapters) => new() {
		Chapters = [.. chapters.Select((files, index) => new ChapterAnswer { Title = $"Chapter {index + 1}", Files = files, Brief = "", Concepts = [] })],
	};

	[Fact]
	public async Task Ensure_MakesThePlanOnTheSessionsAgent_FromEveryFilesDiff() {
		_inference.Answers.Enqueue(Plan([2], [1]));

		await _service.EnsureAsync(Request(), CancellationToken.None);

		var query = Assert.Single(_inference.Queries);
		Assert.Same(Owner, query.Owner);
		Assert.Equal(InferenceModelCategory.Session, query.Category);
		Assert.Contains("Title: Add things", query.Prompt, StringComparison.Ordinal);
		Assert.EndsWith(
			"===== file 1: a.txt\n@@ -1,2 +1,2 @@\n-old a\n+new a\n \n\n===== file 2: b.txt\n@@ -1,2 +1,2 @@\n-old b\n+new b\n ",
			query.Prompt,
			StringComparison.Ordinal);
		Assert.Equal([[B], [A]], _changes.Chapters!.Plan!.Chapters.Select(chapter => chapter.Files));
		Assert.Equal(new ChapterStatus(ChapterRun.Idle, default, ""), _service.Status);
		Assert.Equal([ChapterRun.Making, ChapterRun.Idle], _surface.Runs);
	}

	[Fact]
	public async Task ARefusedOrFailedPlan_SaysWhy_AndTheReviewGoesBackToFiles() {
		_inference.Answers.Enqueue(Plan([1]));
		await _service.EnsureAsync(Request(), CancellationToken.None);

		Assert.Contains("unplaced", _service.Status.Failure, StringComparison.Ordinal);
		Assert.Equal(new ReviewChapters(Review, ReviewOrder.Files, null), _changes.Chapters);

		_inference.Answers.Enqueue("Inference is disabled.");
		await _service.EnsureAsync(Request(), CancellationToken.None);

		Assert.Equal("Inference is disabled.", _service.Status.Failure);
	}

	[Fact]
	public async Task Ensure_PlacesOnlyTheFilesTheSavedPlanLacks_AndMakesNoQueryWhenThereAreNone() {
		_inference.Answers.Enqueue(Plan([2], [1]));
		await _service.EnsureAsync(Request(), CancellationToken.None);
		await _service.EnsureAsync(Request(), CancellationToken.None);
		Assert.Single(_inference.Queries);

		_files.WriteAllText(C, "new c\n");
		_changes.JoinReview(Review, [new(C, "old c\n", true)]);
		_inference.Answers.Enqueue(new ChapterPlacementAnswer { Placed = [new PlacedFileAnswer { File = 1, Chapter = 2 }], NewChapters = [] });
		await _service.EnsureAsync(Request(), CancellationToken.None);

		Assert.Contains("===== file 1: c.txt", _inference.Queries[1].Prompt, StringComparison.Ordinal);
		Assert.DoesNotContain("file 2:", _inference.Queries[1].Prompt, StringComparison.Ordinal);
		Assert.Equal([[B], [A, C]], _changes.Chapters!.Plan!.Chapters.Select(chapter => chapter.Files));
		Assert.Equal([ChapterRun.Making, ChapterRun.Idle, ChapterRun.Placing, ChapterRun.Idle], _surface.Runs);
	}

	[Fact]
	public async Task Rebuild_ReplacesTheSavedPlan() {
		_inference.Answers.Enqueue(Plan([2], [1]));
		await _service.EnsureAsync(Request(), CancellationToken.None);
		_inference.Answers.Enqueue(Plan([1, 2]));

		await _service.RebuildAsync(Request(), CancellationToken.None);

		Assert.Equal([[A, B]], _changes.Chapters!.Plan!.Chapters.Select(chapter => chapter.Files));
	}

	[Fact]
	public async Task Stop_EndsTheRunWithNoPlanAndNoFailure() {
		_inference.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
		var run = _service.EnsureAsync(Request(), CancellationToken.None);
		await Wait.UntilAsync(() => _service.Status.Run == ChapterRun.Making);

		_service.Stop();
		await run;

		Assert.Equal(new ChapterStatus(ChapterRun.Idle, default, ""), _service.Status);
		Assert.Equal(new ReviewChapters(Review, ReviewOrder.Files, null), _changes.Chapters);
	}

	[Fact]
	public async Task APlanThatArrivesAfterItsReviewClosed_IsNotSaved() {
		_inference.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
		_inference.Answers.Enqueue(Plan([2], [1]));
		var run = _service.EnsureAsync(Request(), CancellationToken.None);
		await Wait.UntilAsync(() => _inference.Queries.Count == 1);

		_changes.CloseReview();
		_inference.Hold.SetResult();
		await run;

		_changes.StartReview(Review, ReviewTestChanges.Seed(_files, A, "old a\n"));
		Assert.Null(_changes.Chapters!.Plan);
	}

	[Fact]
	public async Task AFailedPlacement_IsNotAskedForAgainByTheNextListChange_OnlyByTheUserOrNewFiles() {
		_inference.Answers.Enqueue(Plan([1, 2]));
		await _service.EnsureAsync(Request(), CancellationToken.None);
		_files.WriteAllText(C, "new c\n");
		_changes.JoinReview(Review, [new(C, "old c\n", true)]);
		var automatic = Request() with { Origin = InferenceInvocationOrigin.Automatic };

		_inference.Answers.Enqueue("Inference is disabled.");
		await _service.EnsureAsync(automatic, CancellationToken.None);
		Assert.Equal("Inference is disabled.", _service.Status.Failure);
		await _service.EnsureAsync(automatic, CancellationToken.None);
		await _service.EnsureAsync(automatic, CancellationToken.None);
		Assert.Equal(2, _inference.Queries.Count);

		_inference.Answers.Enqueue(new ChapterPlacementAnswer { Placed = [new PlacedFileAnswer { File = 1, Chapter = 1 }], NewChapters = [] });
		await _service.EnsureAsync(Request(), CancellationToken.None);
		Assert.Equal([[A, B, C]], _changes.Chapters!.Plan!.Chapters.Select(chapter => chapter.Files));
	}

	// Flaked 2026-11-30 07:20 UTC, https://github.com/Kapps/weavie/actions/runs/46372542526: the stopped run unwound
	// between the order change and the new request and reset the order to Files. Stop now resets it, never the unwind,
	// and the test holds the unwind until the new request is done (the other interleaving is the test below).
	[Fact]
	public async Task ARequestThatArrivesWhileAStoppedRunUnwinds_ReplacesIt() {
		_inference.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
		_inference.Unwind = new(TaskCreationOptions.RunContinuationsAsynchronously);
		var stopped = _service.EnsureAsync(Request(), CancellationToken.None);
		await Wait.UntilAsync(() => _inference.Queries.Count == 1);
		_service.Stop();

		_inference.Hold = null;
		_inference.Answers.Enqueue(Plan([1, 2]));
		_changes.SetReviewOrder(Review, ReviewOrder.Chapters);
		await _service.EnsureAsync(Request(), CancellationToken.None);
		_inference.Unwind!.SetResult();
		await stopped;

		Assert.Equal(new ReviewChapters(Review, ReviewOrder.Chapters, _changes.Chapters!.Plan), _changes.Chapters);
		Assert.NotNull(_changes.Chapters.Plan);
	}

	[Fact]
	public async Task AnOrderPickedAfterStop_IsNotUndoneByTheStoppedRunsUnwind() {
		_inference.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
		_inference.Unwind = new(TaskCreationOptions.RunContinuationsAsynchronously);
		var stopped = _service.EnsureAsync(Request(), CancellationToken.None);
		await Wait.UntilAsync(() => _inference.Queries.Count == 1);
		_service.Stop();
		_changes.SetReviewOrder(Review, ReviewOrder.Chapters);
		_inference.Unwind!.SetResult();
		await stopped;

		Assert.Equal(new ReviewChapters(Review, ReviewOrder.Chapters, null), _changes.Chapters);
	}

	[Fact]
	public async Task Dismiss_ForgetsAFailure_AndAClosedReviewShowsNone() {
		_inference.Answers.Enqueue("Inference is disabled.");
		await _service.EnsureAsync(Request(), CancellationToken.None);

		_service.Dismiss();
		Assert.Equal("", _service.Status.Failure);

		_service.Refuse(Review, "The agent is still starting.");
		Assert.Equal("The agent is still starting.", _service.Status.Failure);
		_changes.CloseReview();
		_service.ReviewChanged();
		Assert.Equal("", _service.Status.Failure);
	}

	private sealed class Surface : IReviewChapterSurface {
		public ReviewChapterService? Service { get; set; }
		public List<ChapterRun> Runs { get; } = [];
		public void StatusChanged() => Runs.Add(Service!.Status.Run);
	}

	private sealed record Query(InferenceOwner Owner, InferenceModelCategory Category, string Prompt);

	// Answers each query with the next queued value: a typed answer, or a string as the failure's detail.
	private sealed class StubInference : IInferenceService {
		public Queue<object> Answers { get; } = [];
		public List<Query> Queries { get; } = [];
		public TaskCompletionSource? Hold { get; set; }
		// Holds a cancelled query's unwind, so a test chooses where it lands.
		public TaskCompletionSource? Unwind { get; set; }

		public async Task<InferenceResult<TResponse>> QueryAsync<TResponse>(
			InferenceOwner owner,
			InferenceModelCategory category,
			InferenceInput input,
			InferenceResponseType<TResponse> responseType,
			InferenceQueryOptions options,
			CancellationToken ct) {
			Queries.Add(new(owner, category, input.Prompt));
			if (Hold is { } hold) {
				try {
					await hold.Task.WaitAsync(ct);
				} catch (OperationCanceledException) when (Unwind is { } unwind) {
					await unwind.Task;
					throw;
				}
			}
			return Answers.Dequeue() is TResponse answer
				? new InferenceSuccess<TResponse> { Value = answer, Receipt = new() { ProviderId = "session-agent", ModelId = "opus", Duration = TimeSpan.Zero } }
				: new InferenceFailure<TResponse> { Kind = InferenceFailureKind.Disabled, Detail = "Inference is disabled." };
		}
	}
}
