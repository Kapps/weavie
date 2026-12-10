using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Weavie.Core.Agents;
using Weavie.Core.Inference;
using Weavie.Core.Inference.Decisions;
using Weavie.Workflows;

namespace Weavie.Core.Workflows;

/// <summary>What the decision provider suggested for the composer: a workflow, or a role's model.</summary>
public abstract record WorkflowSuggestion {
	/// <summary>It is confident: <paramref name="Choice"/>, or <see langword="null"/> for no workflow.</summary>
	public sealed record Chosen(string? Choice) : WorkflowSuggestion;

	/// <summary>Nothing to apply: it wasn't confident, nothing can start, or inference is off.</summary>
	public sealed record Unchanged : WorkflowSuggestion;

	/// <summary>The decision failed for <paramref name="Reason"/>.</summary>
	public sealed record Failed(string Reason) : WorkflowSuggestion;
}

/// <summary>
/// Suggests the workflow a prompt should start, by judging fit and then ranking the startable workflows, and the model a role
/// should take, as one decision over the provider's models.
/// </summary>
/// <param name="decisions">Answers each question.</param>
/// <param name="history">Keeps the agent-answered decisions' durations.</param>
/// <param name="log">Receives the probabilities and outcome of each workflow suggestion decision.</param>
public sealed partial class WorkflowSuggester(IDecisionService decisions, WorkflowDecisionHistory history, Action<string> log) {
	/// <summary>The label for starting no workflow; its underscore keeps it from ever being a workflow id.</summary>
	public const string NoWorkflow = "no_workflow";

	/// <summary>The positive answer to the workflow fit question.</summary>
	public const string UseWorkflow = "use_workflow";

	/// <summary>The draft does not yet describe an intent the picker can settle.</summary>
	public const string Incomplete = "incomplete";

	private const string RoleInstructions = "Which model should fill the role in the evidence, judging by the work of the stages it runs?";

	private static readonly TimeSpan TimeBudget = TimeSpan.FromSeconds(24);

	/// <summary>
	/// Asks which of <paramref name="startable"/> fits <paramref name="prompt"/>, for the session that would start
	/// from <paramref name="worktree"/>; an answer below <paramref name="minimumConfidence"/> changes nothing.
	/// </summary>
	public async Task<WorkflowSuggestion> SuggestAsync(
		IReadOnlyList<WorkflowDefinition> startable, string prompt, string worktree, double minimumConfidence, InferenceInvocationOrigin origin, CancellationToken ct) {
		ArgumentNullException.ThrowIfNull(startable);
		if (startable.Count == 0) {
			return new WorkflowSuggestion.Unchanged();
		}

		DecisionChoice[] workflows = [.. startable.Select(workflow => new DecisionChoice(workflow.Id, workflow.Description))];
		string offered = string.Join("\n", workflows.Select(workflow => $"{workflow.Label}: {workflow.Description}"));
		var fit = Request(worktree, origin,
			JsonSerializer.SerializeToElement(new SuggestionEvidence(prompt), SuggestionJson.Default.SuggestionEvidence),
			new("A developer is starting a session with a coding agent. Choose the process for the outcome they want. "
				+ "Describing a specific flaw is normally asking the agent to fix it. The user need not explicitly ask for implementation, review, or a pull request. "
				+ "Respect requests that stop at investigation or advice.", [
				new(UseWorkflow, "Run a workflow to deliver a matching change or artifact. Bug reports, usability complaints (for example, an action looks frozen), "
					+ "requests for small improvements, and wishes for a feature imply implementation. Available workflows:\n" + offered),
				new(NoWorkflow, "Start directly when the request ends with information (for example, inspect results and recommend a fix), discussion, or proposals, "
					+ "unless an offered workflow specifically delivers that. Choose this for a clear task outside the catalog."),
				new(Incomplete, "The user is still composing. The text is a fragment, introduction, or unfinished thought that does not yet say what they want."),
			]));
		long started = Stopwatch.GetTimestamp();
		var result = await AskAsync(decisions, history, fit, answer => {
			double share = answer.Probability / answer.Probabilities.Values.Sum();
			string? selected = answer.Choice == NoWorkflow ? null : answer.Choice;
			if (selected == UseWorkflow && workflows.Length == 1) selected = workflows[0].Label;
			WorkflowSuggestion choice = answer.Choice != Incomplete && share >= minimumConfidence ? new WorkflowSuggestion.Chosen(selected) : new WorkflowSuggestion.Unchanged();
			LogDecision(FormattableString.Invariant($"fit at {minimumConfidence:0.00}"), answer, choice);
			return choice;
		}, ct).ConfigureAwait(false);
		if (result is not WorkflowSuggestion.Chosen { Choice: UseWorkflow }) return result;

		var remaining = TimeBudget - Stopwatch.GetElapsedTime(started);
		if (remaining <= TimeSpan.Zero) return new WorkflowSuggestion.Failed("The decision exceeded its time budget.");
		var rank = fit with {
			Question = new("Which available workflow most directly delivers the requested result? Prefer the simpler fitting process when the desired behavior is already specified.", workflows),
			TimeBudget = remaining,
		};
		return await AskAsync(decisions, history, rank, answer => {
			var choice = new WorkflowSuggestion.Chosen(answer.Choice);
			LogDecision("rank", answer, choice);
			return choice;
		}, ct).ConfigureAwait(false);
	}

	private void LogDecision(string question, DecisionAnswer answer, WorkflowSuggestion choice) {
		string applied = choice is WorkflowSuggestion.Chosen chosen ? chosen.Choice ?? NoWorkflow : "abstained";
		string scores = string.Join(", ", answer.Probabilities.Select(entry => FormattableString.Invariant($"{entry.Key} {entry.Value:0.00}")));
		log($"workflow suggestion: {question}: {scores}; {applied}");
	}

	/// <summary>
	/// Asks which of <paramref name="offered"/> should fill <paramref name="role"/>, judged by the stages of
	/// <paramref name="definition"/> that run on it; with fewer than two models there is nothing to ask.
	/// </summary>
	public async Task<WorkflowSuggestion> SuggestRoleAsync(
		WorkflowDefinition definition, string role, IReadOnlyList<AgentControlOption>? offered, string worktree, double minimumConfidence,
		CancellationToken ct) {
		ArgumentNullException.ThrowIfNull(definition);
		if (offered is not { Count: >= 2 }) {
			return new WorkflowSuggestion.Unchanged();
		}

		IReadOnlyList<string> prompts = [.. definition.Chain
			.SelectMany(owner => owner.All.Where(stage => (owner.Opener(stage) ?? stage).Role == role))
			.Select(stage => stage.Run).OfType<WorkflowWork>()
			.Select(work => work.Prompt?.Source ?? $"/{work.Skill} {work.Args?.Source}".TrimEnd())];
		return await AskAsync(decisions, history, Request(worktree, InferenceInvocationOrigin.Automatic,
			JsonSerializer.SerializeToElement(new RoleEvidence(role, prompts), SuggestionJson.Default.RoleEvidence),
			new(RoleInstructions, [.. offered.Select(model => new DecisionChoice(
				model.Id, model.Description is { } description ? $"{model.Label}: {description}" : model.Label))])),
			answer => answer.Probability < minimumConfidence ? new WorkflowSuggestion.Unchanged() : new WorkflowSuggestion.Chosen(answer.Choice),
			ct).ConfigureAwait(false);
	}

	/// <summary>A composer decision for the session that would start from <paramref name="worktree"/>.</summary>
	internal static DecisionRequest Request(string worktree, InferenceInvocationOrigin origin, JsonElement evidence, DecisionQuestion question) => new() {
		Owner = InferenceOwner.Configured(worktree),
		Evidence = evidence,
		Question = question,
		Origin = origin,
		TimeBudget = TimeBudget,
	};

	/// <summary>Asks <paramref name="request"/> and has <paramref name="suggest"/> turn the answer into a suggestion.</summary>
	internal static async Task<WorkflowSuggestion> AskAsync(
		IDecisionService decisions, WorkflowDecisionHistory history, DecisionRequest request, Func<DecisionAnswer, WorkflowSuggestion> suggest, CancellationToken ct) {
		switch (await decisions.DecideAsync(request, ct).ConfigureAwait(false)) {
			case InferenceSuccess<DecisionAnswer> { Value: var answer, Receipt: var receipt }:
				history.Record(receipt);
				return suggest(answer);
			// The user turned suggestions off; that is not a failed one.
			case InferenceFailure<DecisionAnswer> { Kind: InferenceFailureKind.Disabled or InferenceFailureKind.PolicyDenied }
				when request.Origin == InferenceInvocationOrigin.Automatic:
				return new WorkflowSuggestion.Unchanged();
			case InferenceFailure<DecisionAnswer> failure:
				return new WorkflowSuggestion.Failed(failure.Detail);
			default:
				throw new InvalidOperationException("Unknown decision result.");
		}
	}

	private sealed record SuggestionEvidence(string Prompt);

	private sealed record RoleEvidence(string Role, IReadOnlyList<string> Prompts);

	[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
	[JsonSerializable(typeof(SuggestionEvidence))]
	[JsonSerializable(typeof(RoleEvidence))]
	private sealed partial class SuggestionJson : JsonSerializerContext;
}
