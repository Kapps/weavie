using Weavie.Core.Changes;
using Weavie.Core.Corrections;
using Weavie.Core.Inference;

namespace Weavie.Core.Review.Chapters;

/// <summary>What a session's chapter plan is doing.</summary>
public enum ChapterRun {
	/// <summary>Nothing is running.</summary>
	Idle,

	/// <summary>A whole plan is being made.</summary>
	Making,

	/// <summary>New files are being placed into the saved plan.</summary>
	Placing,
}

/// <summary>The state beside a review's order switch.</summary>
/// <param name="Run">What is running.</param>
/// <param name="StartedAt">When it started.</param>
/// <param name="Failure">Why the last run ended without a plan, or empty.</param>
public sealed record ChapterStatus(ChapterRun Run, DateTimeOffset StartedAt, string Failure);

/// <summary>What a plan's query is told about the review, and who answers it.</summary>
/// <param name="Review">The review the plan is for.</param>
/// <param name="Owner">The session's own agent.</param>
/// <param name="Title">The pull request's title, or the review's label.</param>
/// <param name="Description">The pull request's description, or empty.</param>
/// <param name="Origin">Whether a person asked for it.</param>
public sealed record ChapterRequest(
	ReviewContext Review, InferenceOwner Owner, string Title, string Description, InferenceInvocationOrigin Origin);

/// <summary>Where a session's chapter status reaches its page.</summary>
public interface IReviewChapterSurface {
	/// <summary>The status changed.</summary>
	void StatusChanged();
}

/// <summary>
/// Makes a review's chapter plan with one query and places later files with another, one run at a time. A plan is
/// saved only for the review it was asked for. See docs/specs/review-chapters.md.
/// </summary>
public sealed class ReviewChapterService {
	private static readonly ChapterStatus Quiet = new(ChapterRun.Idle, default, "");
	private readonly IInferenceService _inference;
	private readonly SessionChangeTracker _changes;
	private readonly IReviewChapterSurface _surface;
	private readonly TimeProvider _time;
	private readonly object _gate = new();
	private Run? _running;
	// The files a placement last failed on: asked for again only by the user, never by the next list change.
	private string[] _unplaceable = [];

	/// <summary>Creates the service over the session's inference rail, change tracker, and page.</summary>
	public ReviewChapterService(
		IInferenceService inference, SessionChangeTracker changes, IReviewChapterSurface surface, TimeProvider time) {
		ArgumentNullException.ThrowIfNull(inference);
		ArgumentNullException.ThrowIfNull(changes);
		ArgumentNullException.ThrowIfNull(surface);
		ArgumentNullException.ThrowIfNull(time);
		_inference = inference;
		_changes = changes;
		_surface = surface;
		_time = time;
	}

	/// <summary>What is running, and why the last run failed.</summary>
	public ChapterStatus Status { get; private set; } = Quiet;

	/// <summary>Stops the run in flight; nothing it produced is saved and no failure is shown.</summary>
	public void Stop() {
		Run? run;
		bool announced;
		lock (_gate) {
			// Ended here, not when its query unwinds: an unwinding that lands after the reader asks again must not undo that.
			if ((run = _running) is null) return;
			_running = null;
			announced = run.Announced;
			Status = Quiet;
		}
		run.Cancel();
		if (_changes.Chapters is { Plan: null }) _changes.SetReviewOrder(run.Review, ReviewOrder.Files);
		if (announced) _surface.StatusChanged();
	}

	/// <summary>Shows why a plan can't be asked for, as a failed run does.</summary>
	public void Refuse(ReviewContext review, string failure) {
		ArgumentNullException.ThrowIfNull(review);
		lock (_gate) {
			if (_running is not null) return;
			Status = Quiet with { Failure = failure };
		}
		if (_changes.Chapters is { Plan: null }) _changes.SetReviewOrder(review, ReviewOrder.Files);
		_surface.StatusChanged();
	}

	/// <summary>Forgets the last run's failure, once the reader has moved on from it.</summary>
	public void Dismiss() {
		lock (_gate) {
			if (_running is not null || Status == Quiet) return;
			Status = Quiet;
		}
		_surface.StatusChanged();
	}

	/// <summary>
	/// The session's review changed: a run for another source stops, and a closed review shows no failure. Raised
	/// under the tracker's lock, so the run is cancelled from elsewhere.
	/// </summary>
	public void ReviewChanged() {
		var review = _changes.Review;
		lock (_gate) {
			if (_running is { } run) {
				if (review is null || !review.SameSource(run.Review)) _ = Task.Run(run.Cancel);
			} else if (review is null) {
				Status = Quiet;
			}
		}
	}

	/// <summary>
	/// Brings the review's plan up to date with its files: makes one when there is none, places the files a saved one
	/// lacks. A run already in flight covers the request.
	/// </summary>
	public Task EnsureAsync(ChapterRequest request, CancellationToken stopping) => StartAsync(request, rebuild: false, stopping);

	/// <summary>Makes the plan again from nothing, replacing a run in flight.</summary>
	public Task RebuildAsync(ChapterRequest request, CancellationToken stopping) => StartAsync(request, rebuild: true, stopping);

	// A run diffs every file before its first query, so it never starts on its caller's thread.
	private Task StartAsync(ChapterRequest request, bool rebuild, CancellationToken stopping) {
		ArgumentNullException.ThrowIfNull(request);
		return Task.Run(() => RunAsync(request, rebuild, stopping), CancellationToken.None);
	}

	private async Task RunAsync(ChapterRequest request, bool rebuild, CancellationToken stopping) {
		Run run;
		Run? replaced;
		lock (_gate) {
			// A run already stopping covers nothing: it is replaced, as a rebuild replaces any run.
			if (_running is { Cancelled: false } && !rebuild) return;
			replaced = _running;
			_running = run = new(request.Review, stopping);
		}
		replaced?.Cancel();

		string failure = "";
		try {
			// Files that join while a query runs are placed by the next pass.
			while (failure.Length == 0 && await PassAsync(request, rebuild, run).ConfigureAwait(false) is { } outcome) {
				failure = outcome;
				rebuild = false;
			}
		} catch (OperationCanceledException) when (run.Token.IsCancellationRequested) {
		} finally {
			bool current;
			lock (_gate) {
				current = ReferenceEquals(_running, run);
				if (current) {
					_running = null;
					Status = Quiet with { Failure = failure };
				}
			}
			run.Dispose();
			if (current) {
				// A review with no plan to show goes back to its files; a session that is closing changes nothing.
				if (!stopping.IsCancellationRequested && _changes.Chapters is { Plan: null }) _changes.SetReviewOrder(request.Review, ReviewOrder.Files);
				if (run.Announced || failure.Length > 0) _surface.StatusChanged();
			}
		}
	}

	// One query: null when the plan already covers the review, else why it failed, or empty after a plan was saved.
	private async Task<string?> PassAsync(ChapterRequest request, bool rebuild, Run run) {
		var ct = run.Token;
		if (_changes.Review is not { } review || !review.SameSource(request.Review)) return null;
		var changes = _changes.TurnChanges();
		var plan = rebuild ? null : _changes.Chapters?.Plan;
		string[] paths = plan is null ? [.. changes.Select(change => change.Path)] : [.. ChapterPlanning.Unplaced(plan, changes.Select(change => change.Path))];
		if (paths.Length == 0) return null;
		bool placing = plan is not null;
		lock (_gate) {
			if (placing && request.Origin == InferenceInvocationOrigin.Automatic && paths.SequenceEqual(_unplaceable, FileSystem.PathIdentity.Comparer)) return null;
			if (!ReferenceEquals(_running, run)) return null;
			run.Announced = true;
			Status = new(placing ? ChapterRun.Placing : ChapterRun.Making, _time.GetUtcNow(), "");
		}
		_surface.StatusChanged();

		var byPath = changes.ToDictionary(change => change.Path, FileSystem.PathIdentity.Comparer);
		string Name(string path) => Path.GetRelativePath(review.Worktree, path).Replace(Path.DirectorySeparatorChar, '/');
		ChapterFile[] files = [.. paths.Select(path => new ChapterFile(
			path, Name(path), CorrectionDiff.Unified(byPath[path].AcceptedBaselineText, byPath[path].CurrentText)))];

		string refusal;
		ChapterPlan? next;
		if (plan is null) {
			var (answer, failure) = await QueryAsync(
				request, ChapterPlanning.PlanPrompt(request.Title, request.Description, files), ChapterPlanning.PlanType,
				ChapterPlanning.PlanOptions(request.Origin), ct).ConfigureAwait(false);
			if (answer is null) return failure;
			next = ChapterPlanning.Accept(answer, paths, out refusal);
		} else {
			var (answer, failure) = await QueryAsync(
				request, ChapterPlanning.PlacementPrompt(plan, Name, files), ChapterPlanning.PlacementType,
				ChapterPlanning.PlacementOptions(request.Origin), ct).ConfigureAwait(false);
			next = answer is null ? null : ChapterPlanning.Place(plan, answer, paths, out failure);
			refusal = failure;
		}
		lock (_gate) _unplaceable = placing && next is null ? paths : [];
		if (next is null) return refusal;
		_changes.SetChapterPlan(request.Review, next);
		return "";
	}

	private async Task<(T? Value, string Failure)> QueryAsync<T>(
		ChapterRequest request, string prompt, InferenceResponseType<T> type, InferenceQueryOptions options, CancellationToken ct)
		where T : class {
		var result = await _inference.QueryAsync(
			request.Owner, InferenceModelCategory.Session, new InferenceInput { Prompt = prompt, Images = [] }, type, options, ct)
			.ConfigureAwait(false);
		return result is InferenceSuccess<T> success ? (success.Value, "") : (null, ((InferenceFailure<T>)result).Detail);
	}

	// One run: its cancellation, and whether it got as far as a query. Cancelling after it ended does nothing.
	private sealed class Run : IDisposable {
		private readonly CancellationTokenSource _source;
		private readonly object _gate = new();
		private bool _disposed;

		public Run(ReviewContext review, CancellationToken stopping) {
			Review = review;
			_source = CancellationTokenSource.CreateLinkedTokenSource(stopping);
			Token = _source.Token;
		}

		public ReviewContext Review { get; }
		public CancellationToken Token { get; }
		public bool Announced { get; set; }
		public bool Cancelled { get; private set; }

		public void Cancel() {
			lock (_gate) {
				Cancelled = true;
				if (!_disposed) _source.Cancel();
			}
		}

		public void Dispose() {
			lock (_gate) {
				_disposed = true;
				_source.Dispose();
			}
		}
	}
}
