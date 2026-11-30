using System.Text;
using System.Text.Json;
using Weavie.Core.Commands;
using Weavie.Core.Configuration;
using Weavie.Core.Inference;
using Weavie.Core.Review;
using Weavie.Core.Review.Chapters;
using Weavie.Hosting.Messaging;

namespace Weavie.Hosting;

// A git review's order and chapter plan on the `review` feature. See docs/specs/review-chapters.md.
public sealed partial class HostCore {
	private void WireReviewChapters(HostSession session) {
		session.Bus.Feature("review").Handle(
			"setOrder", MessageActivity.ActionFailed("Changing the review order"), WireJson.Default.ReviewOrderMessage, (message, _) => {
				if (SessionChapterSurface.Order(message.Order) is not { } order) throw new ArgumentException($"Unknown review order '{message.Order}'.");
				SetReviewOrder(session, order, InferenceInvocationOrigin.UserInitiated);
				return Task.CompletedTask;
			});
		session.Commands.RegisterHandler(CoreCommands.ReviewRebuildChapters, (_, _) => Task.FromResult(RebuildChapters(session)));
		session.Commands.RegisterHandler(CoreCommands.ReviewStopChapters, (_, _) => {
			session.Chapters.Stop();
			return Task.FromResult(CommandResult.Success());
		});
		session.Commands.RegisterHandler(
			CoreCommands.ReviewWalkThroughConcept, (argsJson, _) => Task.FromResult(WalkThroughConcept(session, argsJson)));
	}

	private void SetReviewOrder(HostSession session, ReviewOrder order, InferenceInvocationOrigin origin) {
		if (session.Changes.Review is not { } review || !session.Changes.SetReviewOrder(review, order)) return;
		session.ChapterSurface.Broadcast();
		if (order != ReviewOrder.Files) RunChapters(session, review, origin, rebuild: false);
	}

	private CommandResult RebuildChapters(HostSession session) {
		if (session.Changes.Review is not { } review) return CommandResult.Failure("No pull request or diff is under review.");
		if (session.Changes.Chapters is not { Order: not ReviewOrder.Files }) session.Changes.SetReviewOrder(review, ReviewOrder.Chapters);
		RunChapters(session, review, InferenceInvocationOrigin.UserInitiated, rebuild: true);
		return CommandResult.Success();
	}

	// A review opening in its source's remembered order, else the setting's; a plan it already has places what is new.
	private void StartReviewChapters(HostSession session) =>
		SetReviewOrder(
			session,
			session.Changes.Chapters?.Order
				?? SessionChapterSurface.Order(_settings.RequireString(CoreSettings.ReviewOrder))
				?? ReviewOrder.Files,
			InferenceInvocationOrigin.Automatic);

	// Files the shown plan has not placed are placed; called wherever the review's list is announced.
	private void PlaceNewReviewFiles(HostSession session) {
		if (session.Changes.Review is { } review && session.Changes.Chapters is { Order: not ReviewOrder.Files, Plan: { } plan }
			&& ChapterPlanning.Unplaced(plan, session.Changes.TurnChanges().Select(change => change.Path)).Count > 0)
			RunChapters(session, review, InferenceInvocationOrigin.Automatic, rebuild: false);
	}

	// A plan takes as long as the model does, so it never occupies the bus request lane.
	private static void RunChapters(HostSession session, ReviewContext review, InferenceInvocationOrigin origin, bool rebuild) {
		if (ChapterRequestFor(session, review, origin, out string refusal) is not { } request) {
			session.Chapters.Refuse(review, refusal);
			return;
		}
		_ = session.Background.Run(stopping => rebuild
			? session.Chapters.RebuildAsync(request, stopping)
			: session.Chapters.EnsureAsync(request, stopping));
	}

	private static ChapterRequest? ChapterRequestFor(
		HostSession session, ReviewContext review, InferenceInvocationOrigin origin, out string refusal) {
		refusal = "";
		var profile = new InferenceProviderProfile { Model = "", Effort = "", FastMode = InferenceFastMode.Inherit };
		if (session.Agent.Controls is { } controls) {
			if (!controls.ControlState.Ready) {
				refusal = "The agent is still starting.";
				return null;
			}
			profile = InferenceControlAxes.SessionProfile(controls.ControlState.Axes);
		}

		string title = review.Label;
		string description = "";
		if (review.PrNumber > 0) {
			if (session.PullRequestOverview.Latest.Detail is not { } detail || detail.Number != review.PrNumber) {
				refusal = "The pull request's title and description have not loaded.";
				return null;
			}
			(title, description) = (detail.Title, detail.Body);
		}
		return new(review, InferenceOwner.OfSession(session.WorkspaceRoot, session.Agent.Provider.Id, profile), title, description, origin);
	}

	private CommandResult WalkThroughConcept(HostSession session, string? argsJson) {
		WalkThroughConceptArgs? args;
		try {
			args = JsonSerializer.Deserialize(argsJson ?? "null", WireJson.Default.WalkThroughConceptArgs);
		} catch (JsonException ex) {
			return CommandResult.Failure($"Walk Through Concept arguments are malformed: {ex.Message}");
		}
		if (session.Changes.Review is not { } review || session.Changes.Chapters?.Plan is not { } plan) return CommandResult.Failure("This review has no chapters.");
		int index = plan.Chapters.ToList().FindIndex(candidate => candidate.Id == args?.Chapter);
		var concept = index < 0 ? null : plan.Chapters[index].Concepts.FirstOrDefault(candidate => candidate.Name == args?.Concept);
		if (concept is null) return CommandResult.Failure("That chapter does not list that concept.");
		if (session.Agent.SideConversations is not { } sideConversations) return CommandResult.Failure("Walk Through needs an ACP agent.");
		if (_drainInputFrozen) return CommandResult.Failure("Agent input is paused while Weavie restarts.");

		try {
			session.AcceptAgentSubmission(
				new HostSession.AgentSubmitMessage(Guid.NewGuid().ToString("N"), WalkThroughAsk(review, plan, index, concept), "prompt", string.Empty, null, null, null),
				sideConversations.AskAside);
			return CommandResult.Success();
		} catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) {
			return CommandResult.Failure(ex.Message);
		}
	}

	internal static string WalkThroughAsk(ReviewContext review, ChapterPlan plan, int index, ChapterConcept concept) {
		var chapter = plan.Chapters[index];
		var ask = new StringBuilder($"Publish a walkthrough of \"{concept.Name}\", for someone reviewing {review.Label}.\n")
			.Append(concept.What).Append('\n');
		void Files(Chapter of) {
			foreach (string path in of.Files) ask.Append("\n- ").Append(Path.GetRelativePath(review.Worktree, path).Replace(Path.DirectorySeparatorChar, '/'));
		}
		ask.Append($"Chapter {index + 1}, \"{chapter.Title}\", builds on it. Its files:");
		Files(chapter);
		int source = plan.Chapters.ToList().FindIndex(candidate => candidate.Id == concept.From);
		if (source < 0) {
			ask.Append("\nIt comes from the code as it was before this change.");
		} else {
			ask.Append($"\nIt is introduced in chapter {source + 1}, \"{plan.Chapters[source].Title}\":");
			Files(plan.Chapters[source]);
		}
		return ask.Append("\nDo not edit files.").ToString();
	}

	internal sealed record ReviewOrderMessage(string Order);

	internal sealed record WalkThroughConceptArgs(int Chapter, string Concept);
}
