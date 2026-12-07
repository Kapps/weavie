using System.Text.Json;
using Weavie.Scripts;
using Xunit;

namespace Weavie.Core.Tests.Scripts;

[Collection("Settings")]
public sealed class ScriptToolsTests : IAsyncLifetime {
	private readonly ScriptFixture _fixture = new();

	public Task InitializeAsync() => _fixture.OpenAsync();

	public Task DisposeAsync() => _fixture.DisposeAsync().AsTask();

	[Fact]
	public async Task ArmScriptArmsIt_AndListScriptsReportsItsStateAndLastRun() {
		using var armed = await _fixture.CallAsync(ScriptFixture.Token, "armScript",
			"""{"name":"pr","description":"Watch the PR","script":"gh pr checks","interval":"once","timeLimitSeconds":"30"}""");
		var run = await _fixture.Process.NextAsync();
		run.Print("all green");
		run.End(0);
		await Wait.UntilAsync(() => _fixture.Script("pr").State == ScriptState.Done);

		using var listed = await _fixture.CallAsync(ScriptFixture.Token, "listScripts", "{}");

		Assert.StartsWith("Armed script 'pr' (id ", ScriptFixture.Text(armed), StringComparison.Ordinal);
		Assert.Equal("gh pr checks", run.Launch.Script);
		using var json = JsonDocument.Parse(ScriptFixture.Text(listed));
		var script = Assert.Single(json.RootElement.GetProperty("scripts").EnumerateArray());
		Assert.Equal(("pr", "done", "once", 30), (script.GetProperty("name").GetString(), script.GetProperty("state").GetString(),
			script.GetProperty("interval").GetString(), script.GetProperty("timeLimitSeconds").GetInt32()));
		var last = script.GetProperty("lastRun");
		Assert.Equal(("succeeded", 0, "all green"), (last.GetProperty("outcome").GetString(), last.GetProperty("exitCode").GetInt32(), last.GetProperty("output").GetString()));
	}

	[Fact]
	public async Task ListLibraryScriptsReportsTheFolders_AndEachEntryValidShadowedOrInvalid() {
		var library = _fixture.Library;
		WriteEntry(library.PersonalFolder, "watch-pr", "---\ndescription: Personal watch.\nrun: r\ninterval: once\ntimeLimitSeconds: 5\n---\n");
		WriteEntry(library.RepositoryFolder, "watch-pr",
			"---\ndescription: Watch a PR.\nrun: python3 watch.py\ninterval: 60\ntimeLimitSeconds: 30\nparameters:\n  pr:\n    description: The PR.\n  repo:\n    description: owner/name.\n    default: \"\"\n---\n");
		WriteEntry(library.RepositoryFolder, "broken", "no header");

		using var listed = await _fixture.CallAsync(ScriptFixture.Token, "listLibraryScripts", "{}");

		using var json = JsonDocument.Parse(ScriptFixture.Text(listed));
		var folders = json.RootElement.GetProperty("folders");
		Assert.Equal((library.PersonalFolder, library.RepositoryFolder), (folders.GetProperty("personal").GetString(), folders.GetProperty("repository").GetString()));
		var entries = json.RootElement.GetProperty("entries").EnumerateArray().ToList();
		Assert.Equal(
			[("broken", "repository"), ("watch-pr", "repository"), ("watch-pr", "personal")],
			entries.Select(entry => (entry.GetProperty("name").GetString(), entry.GetProperty("scope").GetString())));
		Assert.Equal(
			["name", "scope", "path", "error"],
			entries[0].EnumerateObject().Select(property => property.Name));
		Assert.Equal(
			(Path.Combine(library.RepositoryFolder, "broken"), "SCRIPT.md must start with YAML frontmatter between two '---' lines."),
			(entries[0].GetProperty("path").GetString(), entries[0].GetProperty("error").GetString()));
		var winner = entries[1];
		Assert.False(winner.TryGetProperty("shadowedBy", out _));
		Assert.Equal(("Watch a PR.", "python3 watch.py", 60, 30), (winner.GetProperty("description").GetString(), winner.GetProperty("run").GetString(),
			winner.GetProperty("interval").GetInt32(), winner.GetProperty("timeLimitSeconds").GetInt32()));
		Assert.Equal(
			"""[{"name":"pr","description":"The PR."},{"name":"repo","description":"owner/name.","default":""}]""",
			winner.GetProperty("parameters").GetRawText());
		Assert.Equal(("repository", "once"), (entries[2].GetProperty("shadowedBy").GetString(), entries[2].GetProperty("interval").GetString()));
	}

	[Fact]
	public async Task ListLibraryScriptsReadsTheFoldersAtEachCall_AndAScriptCanCallIt() {
		using var empty = await _fixture.CallAsync(ScriptFixture.Token, "listLibraryScripts", "{}");
		Assert.Equal("[]", JsonDocument.Parse(ScriptFixture.Text(empty)).RootElement.GetProperty("entries").GetRawText());
		WriteEntry(_fixture.Library.PersonalFolder, "later", "---\ndescription: d\nrun: r\ninterval: once\ntimeLimitSeconds: 5\n---\n");
		await _fixture.ArmAsync("caller", 60, 30);
		var running = await _fixture.Process.NextAsync();

		using var listed = await _fixture.CallAsync(running.Launch.Environment["WEAVIE_MCP_TOKEN"], "listLibraryScripts", "{}");

		Assert.False(ScriptFixture.IsError(listed));
		Assert.Equal("later", Assert.Single(JsonDocument.Parse(ScriptFixture.Text(listed)).RootElement.GetProperty("entries").EnumerateArray()).GetProperty("name").GetString());
	}

	private const string WatchHeader =
		"---\ndescription: Watch a PR.\nrun: python3 watch.py\ninterval: 60\ntimeLimitSeconds: 30\n"
		+ "parameters:\n  pr:\n    description: The PR.\n  draft:\n    description: Drafts too.\n    default: \"false\"\n---\n";

	[Fact]
	public async Task ArmScriptArmsALibraryEntry_AndListScriptsReportsItsSourceAndParameters() {
		WriteEntry(_fixture.Library.RepositoryFolder, "watch", WatchHeader);

		using var armed = await _fixture.CallAsync(ScriptFixture.Token, "armScript",
			"""{"name":"pr-1395","library":"watch","parameters":{"pr":1395,"draft":true},"interval":"once"}""");

		var run = await _fixture.Process.NextAsync();
		Assert.Equal(("python3 watch.py", "1395", "true"), (run.Launch.Script, run.Launch.Environment["pr"], run.Launch.Environment["draft"]));
		Assert.Matches("^Armed script 'pr-1395' \\(id [0-9a-f]+\\) from library entry 'watch' \\(repository\\): it runs once, starting now, each run limited to 30 s\\.$",
			ScriptFixture.Text(armed));
		using var listed = await _fixture.CallAsync(ScriptFixture.Token, "listScripts", "{}");
		var script = Assert.Single(JsonDocument.Parse(ScriptFixture.Text(listed)).RootElement.GetProperty("scripts").EnumerateArray());
		var library = script.GetProperty("library");
		Assert.Equal(("watch", "repository", Path.Combine(_fixture.Library.RepositoryFolder, "watch"), "Watch a PR."),
			(library.GetProperty("name").GetString(), library.GetProperty("scope").GetString(), library.GetProperty("path").GetString(), script.GetProperty("description").GetString()));
		Assert.Equal("""{"pr":"1395","draft":"true"}""", script.GetProperty("parameters").GetRawText());
	}

	[Fact]
	public async Task AnInlineScriptListsNoLibrary() {
		await _fixture.ArmAsync("plain", null, 5);

		using var listed = await _fixture.CallAsync(ScriptFixture.Token, "listScripts", "{}");

		var script = Assert.Single(JsonDocument.Parse(ScriptFixture.Text(listed)).RootElement.GetProperty("scripts").EnumerateArray());
		Assert.False(script.TryGetProperty("library", out _));
		Assert.False(script.TryGetProperty("parameters", out _));
	}

	private static void WriteEntry(string folder, string name, string header) {
		Directory.CreateDirectory(Path.Combine(folder, name));
		File.WriteAllText(Path.Combine(folder, name, "SCRIPT.md"), header);
	}

	[Theory]
	[InlineData("""{"name":"a","description":"d","script":"s","timeLimitSeconds":5}""", "armScript with 'script' requires")]
	[InlineData("""{"name":"a","description":"d","interval":5,"timeLimitSeconds":5}""", "armScript takes 'script' (shell text) or 'library'")]
	[InlineData("""{"name":"a","script":"s","library":"watch"}""", "armScript takes 'script' or 'library', not both.")]
	[InlineData("""{"name":"a","description":"d","script":"s","interval":5,"timeLimitSeconds":5,"parameters":{"pr":1}}""", "'parameters' belong to a library entry")]
	[InlineData("""{"name":"a","library":"watch","parameters":[1]}""", "'parameters' must be an object")]
	[InlineData("""{"name":"a","library":"watch","parameters":{"pr":{"n":1}}}""", "Parameter 'pr' must be a string, number or boolean.")]
	[InlineData("""{"name":"a","library":"watch","parameters":{"pr":1,"pr":2}}""", "Parameter 'pr' is given twice.")]
	[InlineData("""{"name":"a","library":"watch","interval":"soon"}""", "'interval' must be a whole number of seconds, or \"once\".")]
	[InlineData("""{"name":"a","library":"watch","timeLimitSeconds":"long"}""", "'timeLimitSeconds' must be a whole number of seconds.")]
	[InlineData("""{"name":"a","library":"watch"}""", "Library entry 'watch' needs 'pr' (The PR.).")]
	[InlineData("""{"name":"a","library":"absent"}""", "The library has no entry 'absent'. Its entries are: watch.")]
	[InlineData("""{"name":"a","description":"d","script":"s","interval":0,"timeLimitSeconds":5}""", "'interval' must be")]
	[InlineData("""{"name":"a","description":"","script":"s","interval":5,"timeLimitSeconds":5}""", "needs a 'description'")]
	public async Task ArmScriptRefusesWhatItCannotArm(string arguments, string reason) {
		WriteEntry(_fixture.Library.PersonalFolder, "watch", WatchHeader);
		using var refused = await _fixture.CallAsync(ScriptFixture.Token, "armScript", arguments);

		Assert.True(ScriptFixture.IsError(refused));
		Assert.Contains(reason, ScriptFixture.Text(refused), StringComparison.Ordinal);
		Assert.Empty(_fixture.Scripts.Snapshot());
	}

	[Fact]
	public async Task AScriptReArmingItsOwnName_InstallsItsSuccessor() {
		var first = await _fixture.ArmAsync("self", 60, 30);
		var running = await _fixture.Process.NextAsync();

		using var armed = await _fixture.CallAsync(running.Launch.Environment["WEAVIE_MCP_TOKEN"], "armScript",
			"""{"name":"self","description":"re-armed","script":"echo again","interval":30,"timeLimitSeconds":30}""");

		Assert.False(ScriptFixture.IsError(armed));
		var next = await _fixture.Process.NextAsync();
		Assert.NotEqual(first.Id, next.Launch.ScriptId);
		Assert.Equal(("re-armed", ScriptState.Running), (_fixture.Script("self").Description, _fixture.Script("self").State));
	}
}
