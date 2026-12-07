using Xunit;

namespace Weavie.Scripts.Tests;

public sealed class ArmedScriptsLibraryTests : IAsyncLifetime {
	private const string Header =
		"---\ndescription: Watch a PR.\nrun: python3 \"$WEAVIE_SCRIPT_DIR/watch.py\"\ninterval: 60\ntimeLimitSeconds: 30\n"
		+ "parameters:\n  pr:\n    description: The PR number.\n  repo:\n    description: owner/name.\n    default: me/app\n---\n";

	private readonly ScriptFixture _fixture = new();

	public async Task InitializeAsync() {
		await _fixture.OpenAsync();
		_fixture.Library.Add("personal/watch-pr/SCRIPT.md", Header);
		_fixture.Library.Add("personal/watch-pr/watch.py", "print('watch')");
		_fixture.Library.Add("personal/watch-pr/lib/gh.py", "gh");
	}

	public Task DisposeAsync() => _fixture.DisposeAsync().AsTask();

	private Task<ArmedScript> ArmAsync(string name, Dictionary<string, string> parameters) =>
		_fixture.Scripts.ArmFromLibraryAsync(new LibraryScriptArming(name, "watch-pr", parameters, null, null, null), CancellationToken.None);

	private IEnumerable<string> Copies => _fixture.Library.Paths.Where(path => path.StartsWith("copies/", StringComparison.Ordinal));

	[Fact]
	public async Task ArmsTheEntrysRunLine_WithItsHeaderAndEveryParameterValue_OverACopyOfItsFiles() {
		var armed = await ArmAsync("pr-12", new() { ["pr"] = "12" });

		var run = await _fixture.Process.NextAsync();
		Assert.Equal("python3 \"$WEAVIE_SCRIPT_DIR/watch.py\"", run.Launch.Script);
		Assert.Equal(("pr-12", "Watch a PR.", 60L, 30L), (armed.Name, armed.Description, armed.IntervalSeconds!.Value, armed.TimeLimitSeconds));
		var source = armed.Library!;
		Assert.Equal(("watch-pr", ScriptScope.Personal), (source.Entry, source.Scope));
		Assert.Equal(new Dictionary<string, string> { ["pr"] = "12", ["repo"] = "me/app" }, source.Parameters);
		Assert.Equal(_fixture.Scripts.CopyFolder(armed).Replace('\\', '/'), $"copies/{armed.Id}");
		Assert.Equal(
			[$"copies/{armed.Id}/SCRIPT.md", $"copies/{armed.Id}/lib/gh.py", $"copies/{armed.Id}/watch.py"],
			Copies.Order(StringComparer.Ordinal));
		Assert.Equal("print('watch')", _fixture.Library.ReadText($"copies/{armed.Id}/watch.py"));
	}

	[Fact]
	public async Task TheArmOverridesTheDescriptionAndSchedule() {
		var armed = await _fixture.Scripts.ArmFromLibraryAsync(
			new LibraryScriptArming("once", "watch-pr", new Dictionary<string, string> { ["pr"] = "1", ["repo"] = "" }, "Check once.", new ScriptInterval(null), 5),
			CancellationToken.None);

		Assert.Equal(("Check once.", (long?)null, 5L, ""), (armed.Description, armed.IntervalSeconds, armed.TimeLimitSeconds, armed.Library!.Parameters["repo"]));
	}

	[Fact]
	public async Task TheRepositoryEntryWinsOverThePersonalOne() {
		_fixture.Library.Add("worktree/.weavie/scripts/watch-pr/SCRIPT.md", Header.Replace("Watch a PR.", "Repository watch.", StringComparison.Ordinal));

		var armed = await ArmAsync("pr", new() { ["pr"] = "1" });

		Assert.Equal(("Repository watch.", ScriptScope.Repository), (armed.Description, armed.Library!.Scope));
		Assert.Equal([$"copies/{armed.Id}/SCRIPT.md"], Copies);
	}

	[Fact]
	public async Task OneEntryArmsTwiceUnderTwoNames() {
		var first = await ArmAsync("pr-1", new() { ["pr"] = "1" });
		var second = await ArmAsync("pr-2", new() { ["pr"] = "2" });

		Assert.Equal(2, _fixture.Scripts.Snapshot().Count(script => script.Live));
		Assert.NotEqual(_fixture.Scripts.CopyFolder(first), _fixture.Scripts.CopyFolder(second));
		Assert.Equal(6, Copies.Count());
	}

	[Fact]
	public async Task TheSavedDocumentKeepsTheSource() {
		await ArmAsync("pr", new() { ["pr"] = "7" });

		var saved = Assert.Single(ArmedScriptsDocument.Read(_fixture.Store.Document.Write()).Scripts).Library!;

		Assert.Equal(("watch-pr", ScriptScope.Personal, "personal/watch-pr", "7"), (saved.Entry, saved.Scope, saved.Path.Replace('\\', '/'), saved.Parameters["pr"]));
	}

	[Theory]
	[InlineData("absent", "{}", "The library has no entry 'absent'. Its entries are: watch-pr. Nothing was armed.")]
	[InlineData("watch-pr", "{}", "Library entry 'watch-pr' needs 'pr' (The PR number.). Nothing was armed.")]
	[InlineData("watch-pr", "pr=1,branch=x,author=y", "Library entry 'watch-pr' has no parameter 'author', 'branch'; it declares pr, repo. Nothing was armed.")]
	public async Task RefusesWhatItCannotArm_LeavingNothingBehind(string entry, string parameters, string error) {
		var given = parameters == "{}" ? [] : parameters.Split(',').Select(pair => pair.Split('=')).ToDictionary(pair => pair[0], pair => pair[1]);

		var refused = await Assert.ThrowsAsync<ScriptException>(() =>
			_fixture.Scripts.ArmFromLibraryAsync(new LibraryScriptArming("pr", entry, given, null, null, null), CancellationToken.None));

		Assert.Equal(error, refused.Message);
		Assert.Empty(_fixture.Scripts.Snapshot());
		Assert.Empty(Copies);
	}

	[Fact]
	public async Task RefusesAnInvalidEntryWithItsErrorAndPath() {
		_fixture.Library.Add("personal/broken/SCRIPT.md", "---\nrun: r\n---\n");

		var refused = await Assert.ThrowsAsync<ScriptException>(() =>
			_fixture.Scripts.ArmFromLibraryAsync(new LibraryScriptArming("b", "broken", new Dictionary<string, string>(), null, null, null), CancellationToken.None));

		Assert.Equal($"Library entry 'broken' at {Path.Combine("personal", "broken")} is invalid: SCRIPT.md needs 'description'. Nothing was armed.", refused.Message);
	}

	[Fact]
	public async Task AnEmptyLibrarySaysSo() {
		_fixture.Library.DeleteFolder("personal");

		var refused = await Assert.ThrowsAsync<ScriptException>(() => ArmAsync("pr", new() { ["pr"] = "1" }));

		Assert.Equal("The library has no entry 'watch-pr'. The library has no valid entries. Nothing was armed.", refused.Message);
	}

	[Fact]
	public async Task RefusesAnOverrideOutOfBounds() {
		await Assert.ThrowsAsync<ScriptException>(() => _fixture.Scripts.ArmFromLibraryAsync(
			new LibraryScriptArming("pr", "watch-pr", new Dictionary<string, string> { ["pr"] = "1" }, null, new ScriptInterval(0), null), CancellationToken.None));

		Assert.Empty(Copies);
	}

	[Fact]
	public async Task AFailedCopyRefusesTheArmAndRemovesWhatWasCopied() {
		_fixture.Library.FailCopy = "personal/watch-pr/watch.py";

		var refused = await Assert.ThrowsAsync<ScriptException>(() => ArmAsync("pr", new() { ["pr"] = "1" }));

		Assert.StartsWith("Library entry 'watch-pr' could not be copied from ", refused.Message, StringComparison.Ordinal);
		Assert.EndsWith("Disk full. Nothing was armed.", refused.Message, StringComparison.Ordinal);
		Assert.Empty(_fixture.Scripts.Snapshot());
		Assert.Empty(Copies);
	}

	[Fact]
	public async Task AnArmRefusedAfterTheCopyRemovesTheCopy() {
		Assert.True(_fixture.Scripts.TryCloseForUnload(pause: true, out _));

		await Assert.ThrowsAsync<ScriptException>(() => ArmAsync("pr", new() { ["pr"] = "1" }));

		Assert.Empty(Copies);
	}

	[Fact]
	public async Task AnInlineScriptHasNoSource() =>
		Assert.Null((await _fixture.ArmAsync("plain", null, 5)).Library);

	[Fact]
	public async Task ARunGetsItsCopysFolderAndEveryParameter() {
		var armed = await ArmAsync("pr", new() { ["pr"] = "12" });

		var run = await _fixture.Process.NextAsync();

		Assert.Equal(_fixture.Scripts.CopyFolder(armed), run.Launch.Environment["WEAVIE_SCRIPT_DIR"]);
		Assert.Equal(("12", "me/app"), (run.Launch.Environment["pr"], run.Launch.Environment["repo"]));
	}

	[Fact]
	public async Task AnInlineScriptGetsNoLibraryVariables() {
		await _fixture.ArmAsync("plain", null, 5);

		Assert.False((await _fixture.Process.NextAsync()).Launch.Environment.ContainsKey("WEAVIE_SCRIPT_DIR"));
	}

	[Fact]
	public async Task EditingOrDeletingTheEntryLeavesTheArmedCopy() {
		var armed = await ArmAsync("pr", new() { ["pr"] = "12" });
		(await _fixture.Process.NextAsync()).End(0);
		await Wait.UntilAsync(() => _fixture.Script("pr").State == ScriptState.Armed);
		_fixture.Library.Add("personal/watch-pr/watch.py", "print('edited')");
		_fixture.Library.DeleteFolder("personal/watch-pr");

		_fixture.Time.Advance(TimeSpan.FromSeconds(60));
		var next = await _fixture.Process.NextAsync();

		Assert.Equal(armed.Id, next.Launch.ScriptId);
		Assert.Equal("print('watch')", _fixture.Library.ReadText($"{next.Launch.Environment["WEAVIE_SCRIPT_DIR"]}/watch.py"));
	}

	[Fact]
	public async Task AMissingCopyFailsTheScriptAndWakesTheAgent() {
		var armed = await ArmAsync("pr", new() { ["pr"] = "12" });
		(await _fixture.Process.NextAsync()).End(0);
		await Wait.UntilAsync(() => _fixture.Script("pr").State == ScriptState.Armed);
		_fixture.Library.DeleteFolder(_fixture.Scripts.CopyFolder(armed));

		_fixture.Time.Advance(TimeSpan.FromSeconds(60));
		await Wait.UntilAsync(() => _fixture.Script("pr").State == ScriptState.Failed);

		string expected = $"could not start: its copy of library entry 'watch-pr' is missing from {_fixture.Scripts.CopyFolder(armed)}; arm the entry again";
		Assert.Equal(expected, _fixture.Script("pr").Failure);
		Assert.Contains(expected, Assert.Single(_fixture.Host.Wakes).Text, StringComparison.Ordinal);
		Assert.True(_fixture.Process.Idle);
	}

	private bool HasCopy(ArmedScript script) => _fixture.Library.FolderExists(_fixture.Scripts.CopyFolder(script));

	[Fact]
	public async Task ReplacingAScriptByNameDeletesTheReplacedCopy() {
		var first = await ArmAsync("pr", new() { ["pr"] = "1" });
		var second = await ArmAsync("pr", new() { ["pr"] = "2" });

		Assert.False(HasCopy(first));
		Assert.True(HasCopy(second));
	}

	[Fact]
	public async Task ClearingDeletesEveryCopy() {
		await ArmAsync("pr-1", new() { ["pr"] = "1" });
		await ArmAsync("pr-2", new() { ["pr"] = "2" });

		await _fixture.Scripts.EndAllAsync("the conversation was cleared", CancellationToken.None);

		Assert.Empty(Copies);
	}

	[Fact]
	public async Task AStoppedOrRewoundScriptKeepsItsCopyUntilItsRecordIsPruned() {
		_fixture.KeptRuns = 1;
		var stopped = await ArmAsync("stopped", new() { ["pr"] = "1" });
		_fixture.Host.Turn = 2;
		var rewound = await ArmAsync("rewound", new() { ["pr"] = "2" });

		await _fixture.Scripts.StopAsync(stopped.Id, CancellationToken.None);
		Assert.True(HasCopy(stopped));

		await _fixture.Scripts.EndArmedFromAsync(2, CancellationToken.None);
		Assert.Equal([rewound.Id], _fixture.Scripts.Snapshot().Select(script => script.Id));
		Assert.False(HasCopy(stopped));
		Assert.True(HasCopy(rewound));
	}

	[Fact]
	public async Task AReloadKeepsTheCopy_AndItsNextRunUsesIt() {
		var armed = await ArmAsync("pr", new() { ["pr"] = "1" });
		(await _fixture.Process.NextAsync()).End(0);
		await Wait.UntilAsync(() => _fixture.Script("pr").State == ScriptState.Armed);

		await _fixture.OpenAsync();
		_fixture.Time.Advance(TimeSpan.FromSeconds(60));

		var next = await _fixture.Process.NextAsync();
		Assert.Equal(_fixture.Scripts.CopyFolder(armed), next.Launch.Environment["WEAVIE_SCRIPT_DIR"]);
		Assert.True(HasCopy(armed));
	}

	[Fact]
	public async Task ALoadDeletesCopiesNoSavedScriptOwns() {
		var armed = await ArmAsync("pr", new() { ["pr"] = "1" });
		_fixture.Library.Add("copies/0123456789abcdef/SCRIPT.md", Header);

		await _fixture.OpenAsync();

		Assert.True(HasCopy(armed));
		Assert.False(_fixture.Library.FolderExists("copies/0123456789abcdef"));
	}

	[Fact]
	public async Task AFailedSaveKeepsTheCopyForTheSavedRecord() {
		var armed = await ArmAsync("pr", new() { ["pr"] = "1" });
		_fixture.Store.FailSaves = true;

		await _fixture.Scripts.EndAllAsync("the conversation was cleared", CancellationToken.None);

		Assert.True(HasCopy(armed));
	}

	[Fact]
	public async Task AFailedDeleteIsShownAndTriedAgainAtTheNextLoad() {
		var armed = await ArmAsync("pr", new() { ["pr"] = "1" });
		_fixture.Library.FailDelete = _fixture.Scripts.CopyFolder(armed).Replace('\\', '/');

		await _fixture.Scripts.EndAllAsync("the conversation was cleared", CancellationToken.None);

		Assert.Contains(_fixture.Host.Notices, notice => notice.StartsWith("Weavie couldn't delete the script copy at ", StringComparison.Ordinal)
			&& notice.EndsWith("In use. It tries again when the session next loads.", StringComparison.Ordinal));
		_fixture.Library.FailDelete = null;
		await _fixture.OpenAsync();
		Assert.False(HasCopy(armed));
	}

	[Fact]
	public async Task AFailureWakeNamesTheEntryItsScopeAndPath() {
		var armed = await ArmAsync("pr", new() { ["pr"] = "1" });
		var run = await _fixture.Process.NextAsync();
		run.Print("gh: not found");

		run.End(127);
		await Wait.UntilAsync(() => !_fixture.Host.Wakes.IsEmpty);

		Assert.Equal(
			$"Script 'pr' failed: exit 127 after 0 s; it is stopped.\n\nIt runs library entry 'watch-pr' (personal) from {Path.Combine("personal", "watch-pr")}, "
			+ $"through its copy at {_fixture.Scripts.CopyFolder(armed)}.\n\nIts output:\ngh: not found",
			Assert.Single(_fixture.Host.Wakes).Text);
	}

	[Fact]
	public async Task AnInlineScriptsFailureWakeNamesNoEntry() {
		await _fixture.ArmAsync("plain", null, 5);
		(await _fixture.Process.NextAsync()).End(1);
		await Wait.UntilAsync(() => !_fixture.Host.Wakes.IsEmpty);

		Assert.DoesNotContain("library entry", Assert.Single(_fixture.Host.Wakes).Text, StringComparison.Ordinal);
	}
}
