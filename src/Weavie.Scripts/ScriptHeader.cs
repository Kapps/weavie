using System.Globalization;
using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace Weavie.Scripts;

/// <summary>One parameter a library entry declares.</summary>
/// <param name="Name">The environment variable a run reads it from.</param>
/// <param name="Description">What it is.</param>
/// <param name="Default">Its value when the arm gives none; null makes it required.</param>
public sealed record ScriptParameter(string Name, string Description, string? Default);

/// <summary>A library entry's <c>SCRIPT.md</c> frontmatter. See docs/specs/armed-script-library/requirements.md.</summary>
/// <param name="Description">One line saying what the entry is for.</param>
/// <param name="Run">The shell command line each run executes.</param>
/// <param name="IntervalSeconds">Seconds between run starts; null runs it once.</param>
/// <param name="TimeLimitSeconds">How long one run may take.</param>
/// <param name="Parameters">The declared parameters, in file order.</param>
public sealed partial record ScriptHeader(
	string Description, string Run, long? IntervalSeconds, long TimeLimitSeconds, IReadOnlyList<ScriptParameter> Parameters) {
	/// <summary>The longest description, in characters.</summary>
	public const int MaxDescriptionLength = 200;

	private const string Fence = "---";

	/// <summary>Reads <paramref name="text"/>; throws <see cref="ScriptException"/> with one sentence naming what is wrong.</summary>
	public static ScriptHeader Read(string text) {
		string[] lines = text.ReplaceLineEndings("\n").Split('\n');
		int close = Array.FindIndex(lines, 1, line => line.TrimEnd() == Fence);
		if (lines[0].TrimEnd() != Fence || close < 0) {
			throw new ScriptException("SCRIPT.md must start with YAML frontmatter between two '---' lines.");
		}
		var fields = ReadFields(string.Join('\n', lines[1..close]));
		return new ScriptHeader(
			OneLine(fields, "description", MaxDescriptionLength),
			OneLine(fields, "run", int.MaxValue),
			Scalar(fields, "interval") == "once" ? null : Seconds(fields, "interval", " or \"once\""),
			Seconds(fields, "timeLimitSeconds", ""),
			fields.Parameters);
	}

	private static string OneLine(Fields fields, string key, int maxLength) {
		string value = Scalar(fields, key).Trim();
		if (value.Length == 0 || value.Contains('\n') || value.Length > maxLength) {
			string bound = maxLength == int.MaxValue ? "" : $" of 1 to {maxLength} characters";
			throw new ScriptException($"'{key}' must be one line{bound}.");
		}
		return value;
	}

	private static long Seconds(Fields fields, string key, string orElse) =>
		long.TryParse(Scalar(fields, key), NumberStyles.None, CultureInfo.InvariantCulture, out long seconds) && seconds is >= 1 and <= ArmedScripts.MaxSeconds
			? seconds
			: throw new ScriptException($"'{key}' must be a whole number of seconds from 1 to {ArmedScripts.MaxSeconds}{orElse}.");

	private static string Scalar(Fields fields, string key) =>
		fields.Scalars.TryGetValue(key, out string? value) ? value : throw new ScriptException($"SCRIPT.md needs '{key}'.");

	private sealed record Fields(Dictionary<string, string> Scalars, List<ScriptParameter> Parameters);

	private static Fields ReadFields(string yaml) {
		var fields = new Fields(new Dictionary<string, string>(StringComparer.Ordinal), []);
		try {
			var parser = new Parser(new StringReader(yaml));
			parser.Consume<StreamStart>();
			if (parser.Accept<StreamEnd>(out _)) return fields;
			parser.Consume<DocumentStart>();
			Mapping(parser, "the frontmatter", key => {
				if (key == "parameters") ReadParameters(parser, fields.Parameters);
				else if (key is "description" or "run" or "interval" or "timeLimitSeconds") fields.Scalars[key] = ScalarValue(parser, $"'{key}' must be a single value.");
				else throw new ScriptException($"SCRIPT.md has an unknown field '{key}'.");
			});
			parser.Consume<DocumentEnd>();
			return fields;
		} catch (Exception ex) when (ex is YamlException or InvalidOperationException) {
			throw new ScriptException($"SCRIPT.md's frontmatter is not valid YAML: {ex.Message}");
		}
	}

	private static void ReadParameters(IParser parser, List<ScriptParameter> parameters) =>
		Mapping(parser, "'parameters'", name => {
			if (!ParameterName().IsMatch(name) || name.Equals("PATH", StringComparison.OrdinalIgnoreCase) || name.StartsWith("WEAVIE_", StringComparison.OrdinalIgnoreCase)) {
				throw new ScriptException($"Parameter '{name}' must be a letter or '_' then letters, digits or '_', and not PATH or WEAVIE_* in any case.");
			}
			string? description = null, fallback = null;
			Mapping(parser, $"parameter '{name}'", key => {
				if (key == "description") description = ScalarValue(parser, $"Parameter '{name}' needs a one-value 'description'.").Trim();
				else if (key == "default") fallback = ScalarValue(parser, $"Parameter '{name}' needs a one-value 'default'.");
				else throw new ScriptException($"Parameter '{name}' has an unknown field '{key}'.");
			});
			if (string.IsNullOrEmpty(description)) throw new ScriptException($"Parameter '{name}' needs a 'description'.");
			parameters.Add(new ScriptParameter(name, description, fallback));
		});

	// Reads one mapping of plain keys, handing each key to readValue to consume its value; duplicate keys are refused.
	private static void Mapping(IParser parser, string what, Action<string> readValue) {
		if (!parser.TryConsume<MappingStart>(out var start)) throw new ScriptException($"{Capitalized(what)} must be a mapping.");
		Refuse(start);
		var seen = new HashSet<string>(StringComparer.Ordinal);
		while (!parser.TryConsume<MappingEnd>(out _)) {
			string key = ScalarValue(parser, $"Every key in {what} must be plain text.");
			if (!seen.Add(key)) throw new ScriptException($"{Capitalized(what)} repeats '{key}'.");
			readValue(key);
		}
	}

	private static string ScalarValue(IParser parser, string error) {
		if (!parser.TryConsume<Scalar>(out var scalar)) throw new ScriptException(error);
		Refuse(scalar);
		return scalar.Value;
	}

	private static void Refuse(NodeEvent node) {
		if (!node.Anchor.IsEmpty || !node.Tag.IsEmpty) throw new ScriptException("SCRIPT.md's frontmatter can't use YAML anchors or tags.");
	}

	private static string Capitalized(string what) => char.ToUpperInvariant(what[0]) + what[1..];

	[GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]*$")]
	private static partial Regex ParameterName();
}
