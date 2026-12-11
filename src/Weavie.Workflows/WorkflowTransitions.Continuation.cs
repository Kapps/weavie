using System.Text.Json;

namespace Weavie.Workflows;

// A continuation stage stays open while its owner starts the workflow it names; only then does this run end.
internal sealed partial class WorkflowTransitions {
	private WorkflowStep ContinueIn(WorkflowRun run, WorkflowFrame frame, WorkflowStage stage) {
		run = run with { Frame = frame.Id, Stage = stage.Id, Phase = WorkflowPhase.Open, Decision = null, Asked = null, Attempts = 0, Kickoff = null };
		var buffer = new System.Buffers.ArrayBufferWriter<byte>();
		using (var writer = new Utf8JsonWriter(buffer)) {
			writer.WriteStartObject();
			foreach (var (name, template) in stage.Continuation!.Args) {
				if (!TryArg(run, template, out var value, out string missing)) return Pause(run, missing);
				writer.WritePropertyName(name);
				if (value.Text is { } text) {
					writer.WriteStringValue(text);
				} else {
					writer.WriteStartArray();
					foreach (string item in value.Flat()) writer.WriteStringValue(item);
					writer.WriteEndArray();
				}
			}
			writer.WriteEndObject();
		}
		using var inputs = JsonDocument.Parse(buffer.WrittenMemory);
		// Reports owed to main would otherwise go with this run, so they travel with the user's feedback.
		return new(run, [new WorkflowEffect.ContinueIn(stage.Continuation.Workflow, inputs.RootElement.Clone(), Join(OwedTo(run, null), run.Note))]);
	}

	// An arg that is one reference passes that value as it is; any other is its rendered text.
	private bool TryArg(WorkflowRun run, WorkflowTemplate template, out WorkflowValue value, out string missing) {
		if (template.IsSingleReference(out var reference)) {
			var found = reference.IsRunValue ? ResolveValue(run, reference) : Lookup(run, reference);
			(value, missing) = found is null
				? (WorkflowValue.Empty, $"Stage \"{run.Stage}\" uses {reference}, but stage \"{reference.Scope}\" hasn't reported it.")
				: (found, "");
			return found is not null;
		}
		bool rendered = TryRender(run, template, out string text, out missing);
		value = new WorkflowValue { Text = text };
		return rendered;
	}

	/// <summary>The workflow the open continuation stage names has started, so this run ends as done with no closing summary.</summary>
	public WorkflowStep ContinuedIn(WorkflowRun run) {
		Require(run, WorkflowPhase.Open, "continue from");
		var stage = definition.Stage(run.Stage);
		var continuation = stage.Continuation ?? throw new WorkflowException($"Stage \"{stage.Id}\" of run {run.Id} continues in no workflow.");
		run = Completed(run, stage, entry: false, $"continued in {continuation.Workflow}");
		return new(run with { Phase = WorkflowPhase.Done, Note = "", Kickoff = null }, []);
	}
}
