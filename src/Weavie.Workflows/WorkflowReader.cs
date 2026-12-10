using System.Text.Json.Nodes;

namespace Weavie.Workflows;

/// <summary>A workflow file's definition, or the reasons it has none.</summary>
internal sealed record WorkflowReadResult {
	/// <summary>The definition when the file is valid; otherwise <see langword="null"/>.</summary>
	public required WorkflowDefinition? Definition { get; init; }

	/// <summary>Errors and advisory warnings; warnings may accompany a valid definition.</summary>
	public required IReadOnlyList<WorkflowDiagnostic> Diagnostics { get; init; }
}

/// <summary>Reads workflow file text: YAML, then the schema's shape, then the meaning across fields.</summary>
internal static class WorkflowReader {
	/// <summary>Reads <paramref name="text"/> from a file named <paramref name="fileId"/> (<c>basic-task.yaml</c> → <c>basic-task</c>).</summary>
	/// <remarks>Its continuations are not checked against the workflows they name.</remarks>
	public static WorkflowReadResult Read(string text, string fileId) => Read(text, _ => fileId, null);

	/// <summary>Reads <paramref name="text"/> as <see cref="Read(string, string)"/>, checking each continuation against <paramref name="targets"/>.</summary>
	public static WorkflowReadResult Read(string text, string fileId, Func<string, WorkflowTarget> targets) => Read(text, _ => fileId, targets);

	/// <summary>Reads proposed <paramref name="text"/> that has no file yet, so its own id stands in for the file name.</summary>
	/// <remarks>Its continuations are not checked against the workflows they name.</remarks>
	public static WorkflowReadResult ReadProposal(string text) => Read(text, definition => definition.Id, null);

	/// <summary>Reads proposed <paramref name="text"/> as <see cref="ReadProposal(string)"/>, checking each continuation against <paramref name="targets"/>.</summary>
	public static WorkflowReadResult ReadProposal(string text, Func<string, WorkflowTarget> targets) => Read(text, definition => definition.Id, targets);

	private static WorkflowReadResult Read(string text, Func<WorkflowDefinition, string> fileId, Func<string, WorkflowTarget>? targets) {
		YamlDocument document;
		try {
			document = YamlNodeReader.Read(text);
		} catch (WorkflowFormatException ex) {
			return Failed([WorkflowDiagnostic.Error("", ex.Position, ex.Message)]);
		}

		var check = new WorkflowCheck(document.Positions);
		WorkflowSchema.Root.Check(document.Root, "", check);
		if (check.HasErrors) {
			return Failed(check.Diagnostics);
		}

		var root = document.Root!.AsObject();
		var definition = new WorkflowDefinition {
			Id = Text(root["id"]),
			Description = Text(root["description"]),
			Inputs = root["inputs"] is JsonObject inputs
				? [.. inputs.Select(input => new WorkflowInputSpec {
					Name = input.Key,
					Type = WorkflowValues.ParseType(Text(input.Value).TrimEnd('?')),
					Optional = Text(input.Value).EndsWith('?'),
				})]
				: [],
			Agents = root["agents"] is JsonObject agents
				? [.. agents.Select(agent => new WorkflowAgent {
					Name = agent.Key,
					Provider = Text(agent.Value!["provider"]),
					Model = agent.Value!["model"] is { } model ? Text(model) : null,
					Options = agent.Value!["options"] is JsonObject options
						? options.ToDictionary(option => option.Key, option => Text(option.Value), StringComparer.Ordinal)
						: new Dictionary<string, string>(),
				})]
				: [],
			Stages = [.. root["stages"]!.AsArray().Select((stage, i) => ReadStage(stage!.AsObject(), $"stages[{i}]", check))],
			Summary = root["summary"] is not { } summary ? DefaultSummary
				: Text(summary) switch { "false" => null, "true" => DefaultSummary, _ => Template(summary, "summary", check) },
			SourceText = text,
			Continuations = [],
		};
		definition = definition with { Stages = Resolve(definition.Stages) };
		WorkflowSemantics.Check(definition, fileId(definition), check);
		if (targets is not null && !check.HasErrors) definition = definition with { Continuations = WorkflowContinuationCheck.Check(definition, targets, check) };
		return check.HasErrors ? Failed(check.Diagnostics) : new WorkflowReadResult { Definition = definition, Diagnostics = check.Diagnostics };
	}

	// A reusing stage opens its conversation as the sibling it names does, and a copied output takes its source's type;
	// WorkflowSemantics reports a name that can't.
	private static List<WorkflowStage> Resolve(IReadOnlyList<WorkflowStage> stages) => [.. stages.Select(stage => {
		var children = Resolve(stage.Stages);
		return stage with {
			Stages = children,
			Context = stage.Reuse is { } reused && stages.FirstOrDefault(s => s.Id == reused) is { Reuse: null, Context: not WorkflowContext.Continue } opener
				? opener.Context : stage.Context,
			Outputs = [.. stage.Outputs.Select(output => output.Source is { } source
				&& (stage with { Stages = children }).Copied(source) is { } copied ? output with { Type = copied.Type } : output)],
		};
	})];

	private static WorkflowStage ReadStage(JsonObject stage, string path, WorkflowCheck check) {
		var stages = stage["stages"] is JsonArray list
			? [.. list.Select((child, i) => ReadStage(child!.AsObject(), $"{path}.stages[{i}]", check))]
			: new List<WorkflowStage>();
		return new WorkflowStage {
			Id = Text(stage["id"]),
			If = stage["if"] is { } condition ? Question(condition, $"{path}.if", check) : null,
			Foreach = Template(stage["foreach"], $"{path}.foreach", check),
			Context = stage["context"] switch {
				null => WorkflowContext.Continue,
				JsonObject => WorkflowContext.Fresh,
				var context => Text(context) switch {
					"continue" => WorkflowContext.Continue,
					"fork" => WorkflowContext.Fork,
					"fresh" => WorkflowContext.Fresh,
					_ => throw new InvalidOperationException("The workflow schema accepted an unknown conversation context."),
				},
			},
			Reuse = stage["context"] is JsonObject reuse ? Text(reuse["reuse"]) : null,
			Agent = stage["agent"] is { } agent ? Text(agent) : null,
			Role = stage["role"] is { } role ? Text(role) : null,
			Run = stage["run"] is JsonObject work ? new WorkflowWork {
				Prompt = Template(work["prompt"], $"{path}.run.prompt", check),
				Skill = work["skill"] is null ? null : Text(work["skill"]),
				Args = Template(work["args"], $"{path}.run.args", check),
			} : null,
			Stages = stages,
			Continuation = Continuation(stage, path, check),
			Outputs = stage["outputs"] is JsonObject outputs
				? [.. outputs.Select(output => Output(output.Key, Text(output.Value), stages.Count > 0, $"{path}.outputs.{output.Key}", check))]
				: [],
			Then = stage["then"] switch {
				null => new WorkflowThen.Sequential(),
				JsonObject decide => new WorkflowThen.Decide(
					Question(decide, $"{path}.then", check),
					[.. decide["choices"]!.AsObject().Select(choice => choice.Value is JsonObject described
						? new WorkflowChoice(choice.Key, Text(described["then"]), described["description"] is { } description ? Text(description) : null)
						: new WorkflowChoice(choice.Key, Text(choice.Value), null))],
					decide["limit"] is null ? null : int.Parse(Text(decide["limit"]), System.Globalization.CultureInfo.InvariantCulture)),
				var target => new WorkflowThen.Goto(Text(target)),
			},
		};
	}

	// A continuation stage only names where the run goes next; every field about its own work or conversation is an error.
	private static WorkflowContinuation? Continuation(JsonObject stage, string path, WorkflowCheck check) {
		if (stage["workflow"] is not JsonObject workflow) return null;
		foreach (string field in ContinuationExcludes.Where(stage.ContainsKey)) {
			check.Add($"{path}.{field}", $"a stage with workflow continues the run in that workflow; it takes no {field}");
		}
		return new WorkflowContinuation {
			Workflow = Text(workflow["id"]),
			Args = workflow["args"] is JsonObject args
				? args.ToDictionary(arg => arg.Key, arg => Template(arg.Value, $"{path}.workflow.args.{arg.Key}", check) ?? WorkflowTemplate.Empty, StringComparer.Ordinal)
				: new Dictionary<string, WorkflowTemplate>(StringComparer.Ordinal),
		};
	}

	private static readonly string[] ContinuationExcludes = ["foreach", "context", "agent", "role", "outputs", "then"];

	// A stage with work declares a type; a stage with stages names the output of one of them it copies.
	private static WorkflowOutputSpec Output(string name, string value, bool holdsStages, string path, WorkflowCheck check) {
		if (!holdsStages) {
			if (WorkflowSchema.ValueTypes.Contains(value)) return new() { Name = name, Type = WorkflowValues.ParseType(value), Source = null };
			check.Add(path, $"\"{value}\" is not a type; a stage with run declares text, url, list, files, or pr");
		} else if (WorkflowTemplate.TryParse(value, out var template, out _) && template.IsSingleReference(out var source)) {
			return new() { Name = name, Type = WorkflowValueType.Text, Source = source };
		} else {
			check.Add(path, "a stage with stages takes each output from one of its stages: \"{{stage.output}}\"");
		}
		return new() { Name = name, Type = WorkflowValueType.Text, Source = null };
	}

	// A question is text (the model answers) or a mapping with `ask` and an optional `by`.
	private static WorkflowQuestion Question(JsonNode node, string path, WorkflowCheck check) => node is JsonObject mapping
		? new WorkflowQuestion {
			Ask = Template(mapping["ask"], $"{path}.ask", check) ?? WorkflowTemplate.Empty,
			Confidence = mapping["confidence"] is { } confidence ? double.Parse(Text(confidence), System.Globalization.CultureInfo.InvariantCulture) : null,
			By = mapping["by"] is { } by && Text(by) == "user" ? WorkflowAnswerer.User : WorkflowAnswerer.Model,
		}
		: new WorkflowQuestion { Ask = Template(node, path, check) ?? WorkflowTemplate.Empty, By = WorkflowAnswerer.Model, Confidence = null };

	private static WorkflowTemplate? Template(JsonNode? node, string path, WorkflowCheck check) {
		if (node is null) {
			return null;
		}

		// A folded YAML scalar (>) keeps its final newline, which would end every rendered question and prompt.
		if (!WorkflowTemplate.TryParse(Text(node).TrimEnd(), out var template, out string error)) {
			check.Add(path, error);
			return null;
		}

		return template;
	}

	private static string Text(JsonNode? node) => node!.GetValue<string>();

	/// <summary>The closing summary's prompt when a workflow sets none of its own.</summary>
	internal static WorkflowTemplate DefaultSummary { get; } = WorkflowTemplate.TryParse(
		"Summarise this run for the user: what changed and what a user now sees or does differently, what review found and "
		+ "anything left open, and links to what the run produced.", out var template, out _) ? template : throw new InvalidOperationException();

	private static WorkflowReadResult Failed(IReadOnlyList<WorkflowDiagnostic> diagnostics) =>
		new() { Definition = null, Diagnostics = diagnostics };
}
