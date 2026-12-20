namespace Weavie.Core.Commands;

// A review's reading order. See docs/specs/review-chapters.md.
public static partial class CoreCommands {
	/// <summary>Shows the review's files by path (web-handled).</summary>
	public const string ReviewShowFiles = "weavie.review.showFiles";

	/// <summary>Shows the review's files grouped into chapters, making the plan when there is none (web-handled).</summary>
	public const string ReviewShowChapters = "weavie.review.showChapters";

	/// <summary>Shows the review one chapter at a time, making the plan when there is none (web-handled).</summary>
	public const string ReviewShowChapter = "weavie.review.showChapter";

	/// <summary>Keeps the pending files of the chapter under the review position and moves to the next chapter (web-handled).</summary>
	public const string ReviewKeepChapter = "weavie.review.keepChapter";

	/// <summary>Moves the review to the next chapter's heading (web-handled).</summary>
	public const string ReviewNextChapter = "weavie.review.nextChapter";

	/// <summary>Moves the review to the previous chapter's heading (web-handled).</summary>
	public const string ReviewPrevChapter = "weavie.review.prevChapter";

	/// <summary>Makes the review's chapter plan again from nothing.</summary>
	public const string ReviewRebuildChapters = "weavie.review.rebuildChapters";

	/// <summary>Stops the chapter plan being made.</summary>
	public const string ReviewStopChapters = "weavie.review.stopChapters";

	/// <summary>Asks the session's agent, in a side conversation, for a walkthrough of one concept a chapter builds on.</summary>
	public const string ReviewWalkThroughConcept = "weavie.review.walkThroughConcept";

	private static void RegisterReviewChapters(CommandRegistry registry) {
		foreach (var (id, title, description, alias) in new[] {
			(ReviewShowFiles, "Show Files by Path", "List the review's files by path.", "files by path"),
			(ReviewShowChapters, "Show Chapters", "Group the review's files into named chapters to read bottom-up. The first time, the session's agent makes the plan.", "review chapters"),
			(ReviewShowChapter, "Show One Chapter", "Show the review one chapter at a time. The first time, the session's agent makes the plan.", "one chapter at a time"),
		}) {
			registry.Register(new CommandDefinition {
				Id = id,
				Title = title,
				RunsIn = CommandLocation.Web,
				Category = "Review",
				When = "reviewChaptersAvailable",
				Description = description,
				Aliases = [alias, "review order", "reading order"],
			});
		}

		foreach (var (id, title, description, alias) in new[] {
			(ReviewKeepChapter, "Keep Chapter", "Keep the pending files of the chapter under the review position, then go to the next chapter.", "accept chapter"),
			(ReviewNextChapter, "Next Chapter", "Go to the next chapter's heading.", "next chapter"),
			(ReviewPrevChapter, "Previous Chapter", "Go to the previous chapter's heading.", "previous chapter"),
		}) {
			registry.Register(new CommandDefinition {
				Id = id,
				Title = title,
				RunsIn = CommandLocation.Web,
				Category = "Review",
				When = "reviewChaptersShown",
				Description = description,
				Aliases = [alias],
			});
		}

		registry.Register(new CommandDefinition {
			Id = ReviewRebuildChapters,
			Title = "Rebuild Chapters",
			RunsIn = CommandLocation.Core,
			OnTimeout = OperationSeverity.ActionFailed,
			Category = "Review",
			When = "reviewChaptersAvailable",
			Description = "Make the review's chapter plan again from nothing. Files already placed may move.",
			Aliases = ["remake chapters", "regenerate chapters", "new chapter plan"],
		});

		registry.Register(new CommandDefinition {
			Id = ReviewStopChapters,
			Title = "Stop Making Chapters",
			RunsIn = CommandLocation.Core,
			OnTimeout = OperationSeverity.ActionFailed,
			Category = "Review",
			When = "reviewChaptersMaking",
			Description = "Stop the chapter plan being made. Nothing is saved.",
			Aliases = ["cancel chapters", "stop chapters"],
		});

		registry.Register(new CommandDefinition {
			Id = ReviewWalkThroughConcept,
			Title = "Walk Through Concept",
			RunsIn = CommandLocation.Core,
			OnTimeout = OperationSeverity.ActionFailed,
			Category = "Review",
			Description = "Ask the session's agent, in a side conversation, for a walkthrough of a concept a chapter builds on.",
			ArgsSchemaJson = """
				{"chapter":{"type":"integer","description":"The chapter's id in the review's plan"},
				 "concept":{"type":"string","description":"The concept's name as the chapter lists it"},
				 "conceptId":{"type":"string","description":"When supplied, require this exact concept row from the plan"}}
				""",
			ShowInPalette = false,
		});
	}
}
