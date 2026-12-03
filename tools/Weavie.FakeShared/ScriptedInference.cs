using System.Text.Json;

namespace Weavie.Fakes;

/// <summary>Answers and records inference requests staged by a test.</summary>
internal static class ScriptedInference {
	/// <summary>
	/// Replaces <c>inference-receipt.txt</c> in <paramref name="directory"/> whole. Weavie runs inferences in parallel
	/// (one model suggestion per workflow role), and two fakes writing the file in place collide on Windows.
	/// </summary>
	public static async Task RecordAsync(string directory, string query) {
		string staged = Path.Combine(directory, $"inference-receipt.{Environment.ProcessId}.tmp");
		await File.WriteAllTextAsync(staged, query).ConfigureAwait(false);
		File.Move(staged, Path.Combine(directory, "inference-receipt.txt"), true);
	}

	/// <summary>Returns the staged response, or matches one of several distributions to the question's offered labels.</summary>
	public static string Answer(string directory, string query) {
		string path = Path.Combine(directory, "inference-distributions.json");
		if (!File.Exists(path)) {
			string answer = Path.Combine(directory, "inference-answer.json");
			return File.Exists(answer) ? File.ReadAllText(answer) : "{\"accept\":1,\"revise\":0}";
		}

		using var distributions = JsonDocument.Parse(File.ReadAllText(path));
		var labels = Labels(query).ToHashSet(StringComparer.Ordinal);
		return distributions.RootElement.EnumerateArray().Single(distribution =>
			labels.SetEquals(distribution.EnumerateObject().Select(property => property.Name))).GetRawText();
	}

	/// <summary>Reads just the decision's offered choices in declaration order.</summary>
	public static string[] Labels(string query) {
		const string boundary = "Input JSON:\n";
		string input = query[(query.IndexOf(boundary, StringComparison.Ordinal) + boundary.Length)..].Split('\n', 2)[0];
		using var question = JsonDocument.Parse(input);
		return [.. question.RootElement.GetProperty("choices").EnumerateArray().Select(choice => choice.GetProperty("label").GetString()!)];
	}
}
