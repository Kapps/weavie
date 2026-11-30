using Weavie.Core.Review.Chapters;
using Weavie.Hosting.Messaging;

namespace Weavie.Hosting;

/// <summary>Publishes a session's review order, chapter plan and plan status on its <c>review</c> feature.</summary>
internal sealed class SessionChapterSurface : IReviewChapterSurface {
	private readonly HostSession _session;

	public SessionChapterSurface(HostSession session) {
		ArgumentNullException.ThrowIfNull(session);
		_session = session;
	}

	// What a page assumes of a review it has heard nothing about, so an untouched review costs no message.
	private static readonly ReviewChaptersState Untouched = new("files", "idle", 0, "", null);
	private readonly object _gate = new();
	private ReviewChaptersState _published = Untouched;

	/// <inheritdoc/>
	public void StatusChanged() => Broadcast();

	/// <summary>Tells every page of the session its chapters, when they changed since the last time.</summary>
	public void Broadcast() {
		lock (_gate) {
			var state = State();
			if (state == _published) return;
			_published = state;
			Send(_session.Bus.BroadcastTarget, state);
		}
	}

	/// <summary>Tells one joining page the session's chapters, whatever it held before.</summary>
	public void Replay(MessageTarget target) {
		// Behind the broadcasts' gate, so the page never ends on a state a broadcast has since replaced.
		lock (_gate) Send(target, State());
	}

	private static void Send(MessageTarget target, ReviewChaptersState state) =>
		target.Feature("review").Publish("chapters", WireJson.Default.ReviewChaptersState, state);

	private ReviewChaptersState State() {
		var chapters = _session.Changes.Chapters;
		var status = _session.Chapters.Status;
		return new(
			Name(chapters?.Order ?? ReviewOrder.Files),
			status.Run switch { ChapterRun.Making => "making", ChapterRun.Placing => "placing", _ => "idle" },
			status.Run == ChapterRun.Idle ? 0 : status.StartedAt.ToUnixTimeMilliseconds(),
			status.Failure,
			chapters?.Plan);
	}

	/// <summary>The order a wire name stands for, or null.</summary>
	public static ReviewOrder? Order(string name) => name switch {
		"files" => ReviewOrder.Files,
		"chapters" => ReviewOrder.Chapters,
		"chapter" => ReviewOrder.Chapter,
		_ => null,
	};

	private static string Name(ReviewOrder order) => order switch {
		ReviewOrder.Chapters => "chapters",
		ReviewOrder.Chapter => "chapter",
		_ => "files",
	};
}

/// <summary>A review's order, what its plan is doing, and the plan.</summary>
internal sealed record ReviewChaptersState(string Order, string Run, long StartedAtMs, string Failure, ChapterPlan? Plan);
