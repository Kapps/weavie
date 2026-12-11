using System.Text.RegularExpressions;

namespace Weavie.Workflows;

internal static partial class WorkflowWarnings {
	public static void CheckQuestion(WorkflowQuestion question, string path, bool seesOutputs, WorkflowCheck check) {
		if (question.By != WorkflowAnswerer.Model) return;
		if (!seesOutputs && !question.Ask.References.Any()) {
			check.Warn(path, "the model answering this has no tools or conversation history, and this question references no value; "
				+ "reference the evidence it needs with {{…}}");
		}

		// Placeholders preserve composed paths without interpreting runtime values or reparsing templates.
		string text = Text(question.Ask);
		if (Tokens().Matches(text).Any(match => match.Groups["local"].Success && LooksLikePath(match.Value))) {
			check.Warn(path, "path-like text in this question does not supply file contents; use a complete reference to a files "
				+ "input or output when its contents are needed. Literal paths and suffixes on references are not read");
		}
	}

	// yes and no answer the question as asked; any other label is only a name until it is described.
	public static void CheckChoices(WorkflowThen.Decide decide, string path, WorkflowCheck check) {
		if (decide.Question.By != WorkflowAnswerer.Model || decide.Choices.All(c => c.Name is "yes" or "no")) return;
		foreach (var choice in decide.Choices.Where(c => string.IsNullOrWhiteSpace(c.Description))) {
			check.Warn($"{path}.{choice.Name}", $"choice \"{choice.Name}\" has no description, so the model must guess from the label "
				+ "which answer to the question it stands for; describe what makes it the answer");
		}
	}

	public static void CheckOutputs(WorkflowDefinition definition, WorkflowStage stage, WorkflowQuestion question, string path, WorkflowCheck check) {
		if (question.By != WorkflowAnswerer.Model) return;
		var referenced = question.Ask.References
			.Where(r => WorkflowReferences.TypeOf(definition, r) == WorkflowValueType.Files).ToHashSet();
		foreach (var output in stage.Outputs.Where(o => o.Type == WorkflowValueType.Files)) {
			var reference = new WorkflowReference(stage.Id, output.Name);
			if (!referenced.Contains(reference)) {
				check.Warn(path, $"files output {reference} is not referenced by this model question; its contents will not be read");
			}
		}
	}

	public static void CheckPolling(WorkflowTemplate? prompt, string path, WorkflowCheck check) {
		if (prompt is null) return;
		string text = Text(prompt);
		if (!Polling().IsMatch(text) || ArmsScript().IsMatch(text)) return;
		check.Warn(path, "this prompt asks the agent to check on a timer, which costs a model turn per check; when most checks will "
			+ "find nothing, ask it to arm a script (armScript, or a script library entry from listLibraryScripts) that wakes it "
			+ "only when something changes");
	}

	private static string Text(WorkflowTemplate template) => template.Render(_ => new WorkflowValue { Text = "reference" });

	private static bool LooksLikePath(string text) =>
		(text.IndexOfAny(['/', '\\']) >= 0 && text.Any(char.IsLetter)) || FileName().IsMatch(text);

	[GeneratedRegex("""https?://[^\s<>"'`]+|(?<local>[^\s<>\[\]{}()"'`]+)""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
	private static partial Regex Tokens();

	// "reference" stands for an interval taken from a value; a match after a negation forbids the timer it names.
	[GeneratedRegex(@"(?<!\b(don't|do\s+not|never|no|not|without)\s+(\w+\s+){0,2})(\bevery\s+(\d+|reference|few|a\s+few|couple\s+of|several|two|three|four|five|ten|fifteen|twenty|thirty)\s*(sec(ond)?s?|min(ute)?s?|hours?|(?<=\d\s*)[smh])\b|\bschedul\w*\s+(\w+\s+){0,2}wake-?\s?ups?\b|\bScheduleWakeup\b|(?<!\S)/loop\b)",
		RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
	private static partial Regex Polling();

	[GeneratedRegex(@"\barm(s|ed|ing)?\s+(\S+\s+){0,3}(scripts?|entry|entries)\b|\barmScript\b|\blistLibraryScripts\b|\blibrary\s+entr(y|ies)\b",
		RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
	private static partial Regex ArmsScript();

	[GeneratedRegex(@"(^|[\p{L}\p{N}_-])\.[\p{L}][\p{L}\p{N}_-]*")]
	private static partial Regex FileName();
}
