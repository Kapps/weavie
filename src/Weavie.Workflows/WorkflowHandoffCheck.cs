namespace Weavie.Workflows;

/// <summary>The workflow a handoff names, or why it can't be handed off to.</summary>
internal sealed record WorkflowTarget(WorkflowDefinition? Definition, string? Problem);

/// <summary>Checks each handoff against the workflow it names: that it can start, and that the args fill its inputs.</summary>
internal static class WorkflowHandoffCheck {
	public static void Check(WorkflowDefinition definition, Func<string, WorkflowTarget> targets, WorkflowCheck check) {
		foreach (var (stage, i) in definition.Stages.Select((stage, i) => (stage, i))) {
			if (stage.Handoff is not { } handoff) continue;
			string path = $"stages[{i}]";
			var found = targets(handoff.Workflow);
			if (found.Definition is not { } target) {
				check.Add($"{path}.workflow", found.Problem!);
				continue;
			}
			foreach (string name in handoff.Args.Keys.Where(name => target.Inputs.All(input => input.Name != name))) {
				check.Add($"{path}.args.{name}", $"workflow \"{target.Id}\" declares no input \"{name}\"");
			}
			foreach (var input in target.Inputs.Where(input => !input.Optional && !handoff.Args.ContainsKey(input.Name))) {
				check.Add($"{path}.args", $"workflow \"{target.Id}\" needs input \"{input.Name}\"");
			}
		}
	}
}
