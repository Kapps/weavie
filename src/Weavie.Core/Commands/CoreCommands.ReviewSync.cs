namespace Weavie.Core.Commands;

// Keeping a review current with its remote. See docs/specs/review-state.md.
public static partial class CoreCommands {
	/// <summary>Checks the session's pull request, and the remote branch the open review compares with, for new commits.</summary>
	public const string ReviewCheckUpdates = "weavie.review.checkUpdates";

	/// <summary>Moves the session's branch to its pull request's head (web-handled: unsaved edits are saved first).</summary>
	public const string PullRequestPull = "weavie.pr.pull";

	private static void RegisterReviewSync(CommandRegistry registry) {
		registry.Register(new CommandDefinition {
			Id = ReviewCheckUpdates,
			Title = "Check for Review Updates",
			RunsIn = CommandLocation.Core,
			OnTimeout = OperationSeverity.ActionFailed,
			Category = "Review",
			When = "reviewClosable",
			Description = "Fetch the remote branch the open review compares with, and look at its pull request again. "
				+ "The review updates when its base moved, and says when the pull request has new commits.",
			Aliases = ["refresh review", "fetch review base", "update base branch", "review out of date"],
		});

		registry.Register(new CommandDefinition {
			Id = PullRequestPull,
			Title = "Pull New Commits",
			RunsIn = CommandLocation.Web,
			Category = "Pull Request",
			When = "prPullable",
			Description = "Bring this session's branch up to its pull request's latest commit, also after a force-push. "
				+ "Refused, with the reason, when it would drop commits or uncommitted edits made here.",
			Aliases = ["pull pr", "update pull request", "pull latest commits", "sync pull request", "pr out of date"],
		});
	}
}
