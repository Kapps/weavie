using Weavie.Core.Commands;
using Weavie.Core.Configuration;
using Weavie.Core.Mcp;
using Weavie.Workflows;

namespace Weavie.Core.Workflows;

/// <summary>How Weavie hosts the workflow engine: the names it writes for agents and where workflow files live.</summary>
public static class WeavieWorkflows {
	/// <summary>The registered provider <paramref name="id"/>; throws <see cref="WorkflowException"/> naming the registered ones otherwise.</summary>
	public static Agents.AgentProviderInfo RequireProvider(Agents.AgentProviderRegistry providers, string id) {
		ArgumentNullException.ThrowIfNull(providers);
		return providers.FindInfo(id) ?? throw new WorkflowException(providers.Unregistered(id));
	}

	/// <summary>The non-empty text argument <paramref name="name"/> of a workflow command; throws <see cref="WorkflowException"/> otherwise.</summary>
	public static string Required(System.Text.Json.JsonElement args, string name) => Required(args, name, name);

	/// <summary>The non-empty text <paramref name="name"/> of <paramref name="args"/>, named <paramref name="path"/> when it is missing.</summary>
	public static string Required(System.Text.Json.JsonElement args, string name, string path) =>
		args.ValueKind == System.Text.Json.JsonValueKind.Object && args.TryGetProperty(name, out var value)
			&& value.ValueKind == System.Text.Json.JsonValueKind.String && value.GetString() is { Length: > 0 } text
			? text
			: throw new WorkflowException($"'{path}' is required.");

	/// <summary>Weavie's tool and command names, from their one definition.</summary>
	public static WorkflowVocabulary Vocabulary { get; } = new() {
		Host = "Weavie",
		CompleteStage = McpServer.CompleteStageTool,
		FailStage = McpServer.FailStageTool,
		RunCommand = McpServer.RunCommandTool,
		OpenFile = McpServer.OpenFileTool,
		Answer = CoreCommands.WorkflowAnswer,
		Resume = CoreCommands.WorkflowResume,
		JumpToStage = CoreCommands.WorkflowJumpToStage,
		Cancel = CoreCommands.WorkflowCancel,
	};

	/// <summary>
	/// A runner's environment in <paramref name="worktree"/>: Weavie's names, the live workflow settings, and each
	/// run's <paramref name="documentsDirectory"/> from its id.
	/// </summary>
	public static WorkflowEnvironment Environment(SettingsStore settings, string worktree, Func<string, string> documentsDirectory) {
		ArgumentNullException.ThrowIfNull(settings);
		return new() {
			Worktree = worktree,
			Words = Vocabulary,
			DocumentsDirectory = documentsDirectory,
			MaxStageAttempts = () => (int)settings.RequireInt(WorkflowSettings.MaxStageAttempts),
			OpenReviewItem = () => settings.RequireBool(WorkflowSettings.OpenReviewItem),
			DecisionConfidence = () => settings.RequireNumber(WorkflowSettings.DecisionConfidence),
			Time = TimeProvider.System,
		};
	}

	/// <summary>The workflows visible from <paramref name="worktree"/>: built-in, the user's, and the repository's.</summary>
	public static WorkflowCatalog Catalog(string worktree) =>
		new(worktree, WeaviePaths.WorkflowsDir, WeaviePaths.RepositoryWorkflowsDir(worktree));
}
