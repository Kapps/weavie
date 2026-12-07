using Xunit;

namespace Weavie.Scripts.Tests;

public sealed class ScriptHeaderTests {
	private const string Valid =
		"""
		---
		description: Watch a pull request and wake on a failed check.
		run: python3 "$WEAVIE_SCRIPT_DIR/watch.py"
		interval: 60
		timeLimitSeconds: 30
		parameters:
		  pr:
		    description: The pull request number.
		  repo:
		    description: owner/name.
		    default: ""
		---
		Needs `gh`, signed in.
		""";

	private static ScriptHeader Read(string frontmatter) => ScriptHeader.Read($"---\n{frontmatter}\n---\nnotes");

	private static string Error(string frontmatter) => Assert.Throws<ScriptException>(() => Read(frontmatter)).Message;

	private const string Required = "description: d\nrun: r\ninterval: 5\ntimeLimitSeconds: 9";

	[Fact]
	public void ReadsEveryField_WithParametersInFileOrder() {
		var header = ScriptHeader.Read(Valid.ReplaceLineEndings("\r\n"));

		Assert.Equal("Watch a pull request and wake on a failed check.", header.Description);
		Assert.Equal("python3 \"$WEAVIE_SCRIPT_DIR/watch.py\"", header.Run);
		Assert.Equal(60, header.IntervalSeconds);
		Assert.Equal(30, header.TimeLimitSeconds);
		Assert.Equal(
			[new ScriptParameter("pr", "The pull request number.", null), new ScriptParameter("repo", "owner/name.", "")],
			header.Parameters);
	}

	[Fact]
	public void OnceRunsOnce_AndParametersAreOptional() {
		var header = Read("description: d\nrun: r\ninterval: once\ntimeLimitSeconds: 9");

		Assert.Null(header.IntervalSeconds);
		Assert.Empty(header.Parameters);
	}

	[Fact]
	public void ADefaultKeepsItsTextAsWritten() =>
		Assert.Equal("007", Read($"{Required}\nparameters:\n  n:\n    description: x\n    default: 007").Parameters[0].Default);

	[Theory]
	[InlineData("no frontmatter", "SCRIPT.md must start with YAML frontmatter between two '---' lines.")]
	[InlineData("---\ndescription: d", "SCRIPT.md must start with YAML frontmatter between two '---' lines.")]
	public void RefusesTextWithoutFrontmatter(string text, string error) =>
		Assert.Equal(error, Assert.Throws<ScriptException>(() => ScriptHeader.Read(text)).Message);

	[Theory]
	[InlineData("description", "SCRIPT.md needs 'description'.")]
	[InlineData("run", "SCRIPT.md needs 'run'.")]
	[InlineData("interval", "SCRIPT.md needs 'interval'.")]
	[InlineData("timeLimitSeconds", "SCRIPT.md needs 'timeLimitSeconds'.")]
	public void RefusesAMissingRequiredField(string field, string error) =>
		Assert.Equal(error, Error(string.Join('\n', Required.Split('\n').Where(line => !line.StartsWith(field + ':', StringComparison.Ordinal)))));

	[Fact]
	public void RefusesAnEmptyFrontmatter() => Assert.Equal("SCRIPT.md needs 'description'.", Error(""));

	[Theory]
	[InlineData("description: \"\"", "'description' must be one line of 1 to 200 characters.")]
	[InlineData("description: |\n  two\n  lines", "'description' must be one line of 1 to 200 characters.")]
	[InlineData("run: |\n  a\n  b", "'run' must be one line.")]
	[InlineData("interval: 0", "'interval' must be a whole number of seconds from 1 to 4294967 or \"once\".")]
	[InlineData("interval: 4294968", "'interval' must be a whole number of seconds from 1 to 4294967 or \"once\".")]
	[InlineData("interval: 1.5", "'interval' must be a whole number of seconds from 1 to 4294967 or \"once\".")]
	[InlineData("timeLimitSeconds: once", "'timeLimitSeconds' must be a whole number of seconds from 1 to 4294967.")]
	[InlineData("timeLimitSeconds: -3", "'timeLimitSeconds' must be a whole number of seconds from 1 to 4294967.")]
	public void RefusesAFieldBreakingItsRule(string field, string error) {
		string key = field[..field.IndexOf(':', StringComparison.Ordinal)];
		string rest = string.Join('\n', Required.Split('\n').Where(line => !line.StartsWith(key + ':', StringComparison.Ordinal)));
		Assert.Equal(error, Error($"{rest}\n{field}"));
	}

	[Fact]
	public void TheDescriptionLimitIsTwoHundredCharacters() {
		Assert.Equal(200, Read($"description: {new string('a', 200)}\nrun: r\ninterval: 5\ntimeLimitSeconds: 9").Description.Length);
		Assert.Equal("'description' must be one line of 1 to 200 characters.",
			Error($"description: {new string('a', 201)}\nrun: r\ninterval: 5\ntimeLimitSeconds: 9"));
	}

	[Theory]
	[InlineData("owner: me", "SCRIPT.md has an unknown field 'owner'.")]
	[InlineData("run: again", "The frontmatter repeats 'run'.")]
	[InlineData("tags: [a]", "SCRIPT.md has an unknown field 'tags'.")]
	[InlineData("parameters: [a]", "'parameters' must be a mapping.")]
	[InlineData("parameters:\n  1x:\n    description: d", "Parameter '1x' must be a letter or '_' then letters, digits or '_', and not PATH or WEAVIE_* in any case.")]
	[InlineData("parameters:\n  PATH:\n    description: d", "Parameter 'PATH' must be a letter or '_' then letters, digits or '_', and not PATH or WEAVIE_* in any case.")]
	[InlineData("parameters:\n  WEAVIE_MCP_TOKEN:\n    description: d", "Parameter 'WEAVIE_MCP_TOKEN' must be a letter or '_' then letters, digits or '_', and not PATH or WEAVIE_* in any case.")]
	[InlineData("parameters:\n  Path:\n    description: d", "Parameter 'Path' must be a letter or '_' then letters, digits or '_', and not PATH or WEAVIE_* in any case.")]
	[InlineData("parameters:\n  weavie_dir:\n    description: d", "Parameter 'weavie_dir' must be a letter or '_' then letters, digits or '_', and not PATH or WEAVIE_* in any case.")]
	[InlineData("parameters:\n  pr:\n    default: 1", "Parameter 'pr' needs a 'description'.")]
	[InlineData("parameters:\n  pr:\n    description: d\n    required: true", "Parameter 'pr' has an unknown field 'required'.")]
	[InlineData("parameters:\n  pr: 5", "Parameter 'pr' must be a mapping.")]
	[InlineData("parameters:\n  pr:\n    description: [a]", "Parameter 'pr' needs a one-value 'description'.")]
	[InlineData("parameters:\n  pr:\n    description: d\n  pr:\n    description: e", "'parameters' repeats 'pr'.")]
	public void RefusesAMalformedFieldOrParameter(string extra, string error) =>
		Assert.Equal(error, Error($"{Required}\n{extra}"));

	[Fact]
	public void RefusesAnchorsAndTags() =>
		Assert.Equal("SCRIPT.md's frontmatter can't use YAML anchors or tags.", Error("description: !!str d\nrun: r\ninterval: 5\ntimeLimitSeconds: 9"));

	[Fact]
	public void RefusesInvalidYaml() =>
		Assert.StartsWith("SCRIPT.md's frontmatter is not valid YAML:", Error("description: d\n  run: : x\n\"unclosed"), StringComparison.Ordinal);
}
