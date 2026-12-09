using System.Text.Json;
using Weavie.Core;
using Weavie.Core.Commands;
using Weavie.Core.Json;
using Weavie.Core.Workflows;
using Weavie.Core.Workspaces;
using Weavie.Hosting.Messaging;
using Weavie.Workflows;

namespace Weavie.Hosting;

// A session's workflow run: its run commands, and the run line published on the session's `status` feature.
// See docs/specs/workflows.md.
public sealed partial class HostCore {
	private static readonly JsonElement EmptyInputs = JsonDocument.Parse("{}").RootElement.Clone();

	private void WireWorkflow(HostSession session) {
		var runner = session.Workflow;
		session.Commands.RegisterHandler(CoreCommands.WorkflowRun, (argsJson, _) => RunWorkflowCommand(args => {
			var run = runner.Start(runner.Prepare(
				WeavieWorkflows.Required(args, "workflow"), args.TryGetProperty("inputs", out var inputs) ? inputs : EmptyInputs,
				session.InheritedWorkflowDocuments, new WorkflowStartPrompt(args.GetStringOrEmpty("prompt").Trim(), [])));
			return $"Started run {run.Id} of workflow {run.WorkflowId} at stage {run.Stage}.";
		}, argsJson));
		RegisterRunCommand(session, CoreCommands.WorkflowAnswer,
			(run, args) => runner.Answer(run, Question(args), WeavieWorkflows.Required(args, "choice"), args.GetStringOrEmpty("feedback")),
			"Answered; the run continues.");
		RegisterRunCommand(session, CoreCommands.WorkflowResume, (run, _) => runner.Resume(run), "Resumed the run.");
		RegisterRunCommand(session, CoreCommands.WorkflowJumpToStage,
			(run, args) => runner.Jump(run, WeavieWorkflows.Required(args, "stage")), "Moved the run.");
		RegisterRunCommand(session, CoreCommands.WorkflowCancel, (run, _) => runner.Cancel(run), "Cancelled the run.");
		session.Commands.RegisterHandler(CoreCommands.WorkflowSetRole, (argsJson, _) => RunWorkflowCommand(
			args => WorkflowRoleCommand.Run(args, _workflowRoles, _agentProviders), argsJson));

		SessionRunChanged? published = null;
		void Publish() => PostForSession(session, () => {
			var line = SessionRunLine(session);
			if (line == published) return;
			published = line;
			PostSessionRun(session.Bus.BroadcastTarget, line);
		});
		runner.Changed += () => _workflowDocuments.Bind(session.WorkspaceRoot, session.WorkflowDocumentsDirectory);
		runner.Changed += Publish;
		session.Status.Changed += _ => Publish();
		session.Scripts.Changed += Publish;
		var rail = new Lock();
		runner.Changed += () => PublishRail(session, rail);
		// A rewind or /clear cuts the conversation's rows but never the run, so the rows it cut are recorded again.
		session.Agent.Session.HistoryCut += _ => PublishRail(session, rail);
		PublishRail(session, rail);
	}

	private static int Question(JsonElement args) =>
		args.TryGetProperty("question", out var question) && question.ValueKind == JsonValueKind.Number && question.TryGetInt32(out int number)
			? number
			: throw new WorkflowException("'question' is required: the question number the run is asking, from its stage block.");

	private static void RegisterRunCommand(
		HostSession session, string command, Action<string, JsonElement> act, string success) =>
		session.Commands.RegisterHandler(command, (argsJson, _) => RunWorkflowCommand(args => {
			act(WeavieWorkflows.Required(args, "run"), args);
			return success;
		}, argsJson));

	private static Task<CommandResult> RunWorkflowCommand(Func<JsonElement, string> act, string? argsJson) {
		try {
			using var args = JsonDocument.Parse(string.IsNullOrWhiteSpace(argsJson) ? "{}" : argsJson);
			return Task.FromResult(CommandResult.Success(act(args.RootElement)));
		} catch (Exception ex) when (ex is WorkflowException or JsonException) {
			return Task.FromResult(CommandResult.Failure(ex.Message));
		}
	}

	// A stage on another provider's agent has no card to name it, so the run line does.
	private static string Elsewhere(HostSession session) =>
		session.Workflow.Execution?.Conversation?.Agent is { } agent && agent.Provider != session.Agent.Provider.Id
			? $"{agent.Name} ({agent.Provider}{(agent.Model is { } model ? " " + model : "")})"
			: "";

	private static SessionRunChanged SessionRunLine(HostSession session) =>
		new(
			WorkflowRunSummary.From(session.Workflow.Current, session.Status.Status, session.Scripts.Snapshot().Any(script => script.Live)) is { } summary
				? new SessionRunWire(summary.RunId, summary.Workflow, summary.Stage, summary.State, summary.Reason,
					summary.Agent.Length > 0 ? summary.Agent : Elsewhere(session))
				: null,
			session.Workflow.Current is { } run ? new SessionRunProgressWire(
				run.Id,
				run.WorkflowId,
				run.Phase switch { WorkflowPhase.Done => "done", WorkflowPhase.Cancelled => "cancelled", _ => "" },
				[.. session.Workflow.Progress().Select(stage => new SessionRunBlock(
					stage.Stage, Named(stage.State), stage.Outcome, stage.Visit,
					[.. stage.Tasks.Select(task => new SessionRunTask(task.Task, task.Item, Named(task.State), task.Outcome, task.Visit))]))])
				: null,
			session.Workflow.Problem ?? "");

	private static string Named(WorkflowProgressState state) => JsonNamingPolicy.CamelCase.ConvertName(state.ToString());

	private static void PostSessionRun(MessageTarget target, SessionRunChanged line) =>
		target.Feature("status").Publish("run", WireJson.Default.SessionRunChanged, line);
}

/// <summary>
/// A session's live workflow run as its session-list line shows it; <c>Reason</c> says why it paused, and <c>Agent</c>
/// names the agent the stage runs on when it differs from the session's own (empty otherwise).
/// </summary>
internal sealed record SessionRunWire(string Id, string Workflow, string Stage, WorkflowRunState State, string Reason, string Agent);

/// <summary>
/// A session's run line changed: its live run (<see langword="null"/> when none), its latest run's progress, finished
/// or not, until another starts (<see langword="null"/> when it has had none), and why its saved run couldn't be loaded
/// (empty when it could).
/// </summary>
internal sealed record SessionRunChanged(SessionRunWire? Run, SessionRunProgressWire? Progress, string Problem);

/// <summary>
/// A run's progress through its workflow as written: <c>Ended</c> is empty while it runs, then <c>done</c> or
/// <c>cancelled</c>; one block per stage with work or task list, groups flattened.
/// </summary>
internal sealed record SessionRunProgressWire(string Run, string Workflow, string Ended, IReadOnlyList<SessionRunBlock> Blocks);

/// <summary>
/// One stage's block: <c>State</c> is todo, current, done, skipped, needsYou, or failed; <c>Outcome</c> the first line of its
/// summary; <c>Visit</c> its latest visit (0 before it is reached); <c>Tasks</c> a task list's tasks once known.
/// </summary>
internal sealed record SessionRunBlock(string Stage, string State, string Outcome, int Visit, IReadOnlyList<SessionRunTask> Tasks);

/// <summary>One task of a task list's block, numbered from 1.</summary>
internal sealed record SessionRunTask(int Task, string Item, string State, string Outcome, int Visit);
