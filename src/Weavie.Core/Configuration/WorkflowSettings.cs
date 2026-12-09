namespace Weavie.Core.Configuration;

/// <summary>Registers the workflow settings. See docs/specs/workflows.md.</summary>
public static class WorkflowSettings {
	/// <summary>How many rejected completions of one stage pause the run.</summary>
	public const string MaxStageAttempts = "workflow.maxStageAttempts";

	/// <summary>Whether the agent opens what a workflow's question to the user is about.</summary>
	public const string OpenReviewItem = "workflow.openReviewItem";

	/// <summary>The minimum confidence required for a model decision to route automatically.</summary>
	public const string DecisionConfidence = "workflow.decisionConfidence";

	/// <summary>The confidence required for a workflow suggestion in the new-session composer.</summary>
	public const string SuggestionConfidence = "workflow.suggestionConfidence";

	/// <summary>The workflow the new-session composer preselects.</summary>
	public const string Default = "workflow.default";

	/// <summary>Registers workflow settings into <paramref name="registry"/>.</summary>
	public static void Register(SettingsRegistry registry) {
		ArgumentNullException.ThrowIfNull(registry);
		registry.Register(new SettingDefinition {
			Key = Default,
			Kind = SettingKind.String,
			Owner = SettingOwner.Repo,
			Description = "The workflow id the new-session composer preselects, from listWorkflows; empty for no workflow. It must be "
				+ "valid and declare no inputs. Set it for one repository, or user-wide for every repository without its own.",
			Aliases = ["default workflow", "preselect workflow", "new session workflow"],
			Apply = ApplyMode.Live,
			Default = "",
		});
		RegisterConfidence(registry, SuggestionConfidence, 0.7,
			"Minimum confidence that an offered workflow fits the new-session prompt, or that none fits. The composer ranks fitting workflows separately.",
			["workflow suggestion confidence", "composer confidence"]);
		RegisterConfidence(registry, DecisionConfidence, 0.7,
			"Minimum model confidence to route a workflow decision automatically or apply a suggested role model.",
			["workflow confidence", "decision confidence"]);
		registry.Register(new SettingDefinition {
			Key = MaxStageAttempts,
			Kind = SettingKind.Int,
			Owner = SettingOwner.Machine,
			Description = "How many times a workflow stage's completion can be rejected (missing or mistyped outputs) before the run pauses for you.",
			Aliases = ["workflow attempts", "stage attempts", "workflow retries"],
			Apply = ApplyMode.Live,
			Default = 3L,
			Validate = value => value is long attempts && attempts >= 1
				? ValidationResult.Success
				: ValidationResult.Failure("must be an integer of at least 1"),
		});
		registry.Register(new SettingDefinition {
			Key = OpenReviewItem,
			Kind = SettingKind.Bool,
			Owner = SettingOwner.Machine,
			Description = "When a workflow asks you a question, have the agent open the main document it is about in a preview tab of that session.",
			Aliases = ["workflow open document", "open review document", "workflow auto open"],
			Apply = ApplyMode.Live,
			Default = true,
		});
	}

	private static void RegisterConfidence(SettingsRegistry registry, string key, double threshold, string description, string[] aliases) =>
		registry.Register(new SettingDefinition {
			Key = key,
			Kind = SettingKind.Number,
			Owner = SettingOwner.Machine,
			Description = description,
			Aliases = aliases,
			Apply = ApplyMode.Live,
			Default = threshold,
			Validate = value => value is double confidence && double.IsFinite(confidence) && confidence is >= 0 and <= 1
				? ValidationResult.Success : ValidationResult.Failure("must be a finite number between 0 and 1"),
		});
}
