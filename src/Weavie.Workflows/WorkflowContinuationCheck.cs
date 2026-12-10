namespace Weavie.Workflows;

/// <summary>The workflow a continuation names, or why a run can't continue in it.</summary>
internal sealed record WorkflowTarget(WorkflowDefinition? Definition, string? Problem);

/// <summary>Checks each continuation against the workflow it names: that it can start, and that the args fill its inputs.</summary>
internal static class WorkflowContinuationCheck {
	/// <summary>Checks <paramref name="definition"/>'s continuations; returns the workflows they name that can start.</summary>
	public static IReadOnlyList<WorkflowDefinition> Check(WorkflowDefinition definition, Func<string, WorkflowTarget> targets, WorkflowCheck check) {
		List<WorkflowDefinition> found = [];
		foreach (var (stage, i) in definition.Stages.Select((stage, i) => (stage, i))) {
			if (stage.Continuation is not { } continuation) continue;
			string path = $"stages[{i}]";
			var named = targets(continuation.Workflow);
			if (named.Definition is not { } target) {
				check.Add($"{path}.workflow.id", named.Problem!);
				continue;
			}
			found.Add(target);
			foreach (string name in continuation.Args.Keys.Where(name => target.Inputs.All(input => input.Name != name))) {
				check.Add($"{path}.workflow.args.{name}", $"workflow \"{target.Id}\" declares no input \"{name}\"");
			}
			foreach (var input in target.Inputs.Where(input => !input.Optional && !continuation.Args.ContainsKey(input.Name))) {
				check.Add($"{path}.workflow.args", $"workflow \"{target.Id}\" needs input \"{input.Name}\"");
			}
		}
		return found;
	}
}
