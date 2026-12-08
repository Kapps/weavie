using System.Text.Json.Nodes;
using Weavie.TestSupport;
using Weavie.Workflows;
using Xunit;

namespace Weavie.Workflows.Tests;

public sealed class WorkflowCatalogTests : IDisposable {
	private readonly TempDirectory _dir = new("weavie-workflow-catalog");

	public void Dispose() => _dir.Dispose();

	private string Worktree => _dir.Combine("worktree");

	private string Personal => _dir.Combine("personal");

	private static System.Text.Json.JsonElement NoInputs => System.Text.Json.JsonDocument.Parse("{}").RootElement;

	private WorkflowCatalog Catalog() => TestWorkflows.Catalog(Worktree, Personal);

	private static string Minimal(string id) => $"id: {id}\ndescription: {id} workflow\nstages:\n  - id: a\n    run: {{ prompt: go }}\n";

	[Fact]
	public void EveryBuiltInIsValid() {
		var builtIns = Catalog().List().Where(e => e.Scope == WorkflowScope.BuiltIn).ToList();
		Assert.Equal(["basic-task", "spec-driven", "watch-pr"], builtIns.Select(e => e.Id));
		Assert.All(builtIns, entry => Assert.True(entry.Definition is not null, string.Join("\n", entry.Diagnostics)));
		Assert.All(builtIns, entry => Assert.Equal($"built-in:{entry.Id}.yaml", entry.Path));
		Assert.Equal([["reviewer"], ["planner", "builder", "reviewer"], []], builtIns.Select(entry => entry.Definition!.Roles));
	}

	[Fact]
	public void PrepareFillsEachRoleThroughTheResolverOrLeavesNoLaunch() {
		_dir.WriteFile("worktree/.weavie/workflows/roles.yaml",
			"id: roles\ndescription: d\nstages:\n  - id: a\n    role: planner\n    run: { prompt: go }\n  - id: b\n    role: builder\n    run: { prompt: go }\n");
		static WorkflowAgent Agent(string name) => new() { Name = name, Provider = "p", Model = "m", Options = new Dictionary<string, string>() };

		var launch = Catalog().Prepare("roles", NoInputs, null, WorkflowStartPrompt.None, new FixedRoles([Agent("builder"), Agent("planner")]));

		Assert.Equal(["planner", "builder"], launch.Roles.Select(agent => agent.Name));
		Assert.Contains("planner", Assert.Throws<WorkflowException>(() => Catalog().Prepare("roles", NoInputs)).Message, StringComparison.Ordinal);
		Assert.Throws<InvalidOperationException>(() => Catalog().Prepare("roles", NoInputs, null, WorkflowStartPrompt.None, new Skipping()));
	}

	private sealed class Skipping : IWorkflowRoleResolver {
		public IReadOnlyList<WorkflowAgent> Resolve(WorkflowDefinition definition) => [];
	}

	[Fact]
	public void RepositoryOverridesPersonalOverridesBuiltInAndShadowedEntriesSayBy() {
		_dir.WriteFile("personal/basic-task.yaml", Minimal("basic-task"));
		_dir.WriteFile("worktree/.weavie/workflows/basic-task.yaml", Minimal("basic-task"));
		var entries = Catalog().List().Where(e => e.Id == "basic-task").ToList();
		Assert.Equal(
			[(WorkflowScope.Repository, (WorkflowScope?)null), (WorkflowScope.Personal, WorkflowScope.Repository), (WorkflowScope.BuiltIn, WorkflowScope.Repository)],
			entries.Select(e => (e.Scope, e.ShadowedBy)));
		Assert.Equal("basic-task workflow", entries.Single(e => e.ShadowedBy is null).Definition!.Description);
	}

	[Fact]
	public void BrokenFilesAreListedWithTheirErrorsAndRefuseToResolve() {
		_dir.WriteFile("personal/broken.yaml", "id: broken\ndescription: d\nstages: nope\n");
		var entry = Catalog().List().Single(e => e.Id == "broken");
		Assert.Null(entry.Definition);
		Assert.Contains(entry.Diagnostics, d => d.Path == "stages");
		var ex = Assert.Throws<WorkflowException>(() => Catalog().Prepare("broken", NoInputs));
		Assert.Contains("invalid", ex.Message, StringComparison.Ordinal);
		Assert.Throws<WorkflowException>(() => Catalog().Prepare("missing", NoInputs));
	}

	[Fact]
	public void EditsShowWithoutAnyCaching() {
		var catalog = Catalog();
		Assert.DoesNotContain(catalog.List(), e => e.Id == "fresh");
		_dir.WriteFile("worktree/.weavie/workflows/fresh.yaml", Minimal("fresh"));
		Assert.Contains(catalog.List(), e => e.Id == "fresh");
	}

	[Fact]
	public void ValidateChecksTheWinnerByIdEvenWhenItIsBroken() {
		_dir.WriteFile("personal/ok.yaml", "id: ok\ndescription: d\nstages: nope\n");
		_dir.WriteFile("worktree/.weavie/workflows/ok.yaml", Minimal("ok"));
		_dir.WriteFile("worktree/.weavie/workflows/bad.yaml", Minimal("other"));
		Assert.Empty(Catalog().Validate("ok"));
		Assert.Contains(Catalog().Validate("bad"), d => d.Path == "id");
	}

	[Fact]
	public void ValidateNamesTheWorkflowsWhenTheIdIsUnknown() {
		var ex = Assert.Throws<WorkflowException>(() => Catalog().Validate("missing"));
		Assert.Contains("basic-task", ex.Message, StringComparison.Ordinal);
	}

	[Fact]
	public void ValidateTextChecksAProposalWithoutTouchingAnyFile() {
		_dir.WriteFile("personal/ok.yaml", Minimal("ok"));
		string[] before = Directory.GetFiles(_dir.Path, "*", SearchOption.AllDirectories);
		Assert.Empty(Catalog().ValidateText(Minimal("ok")));
		Assert.Contains(Catalog().ValidateText("id: ok\ndescription: d\nstages: nope\n"), d => d.Path == "stages");
		Assert.Equal(before, Directory.GetFiles(_dir.Path, "*", SearchOption.AllDirectories));
		Assert.Equal(Minimal("ok"), File.ReadAllText(_dir.Combine("personal", "ok.yaml")));
	}

	[Fact]
	public void ValidateTextReportsWarnings() {
		string text = "id: w\ndescription: d\nstages:\n  - id: a\n    run: { prompt: go }\n    if: is it ready?\n";
		Assert.Contains(Catalog().ValidateText(text), d => d.IsWarning);
	}

	[Fact]
	public void ForkCopiesABuiltInIntoANewFolderAndWinsExactlyAsWritten() {
		string builtIn = Catalog().List().Single(e => e.Id == "basic-task").Definition!.SourceText;
		string path = Catalog().Fork("basic-task", WorkflowScope.Personal);
		Assert.Equal(_dir.Combine("personal", "basic-task.yaml"), path);
		Assert.Equal(builtIn, File.ReadAllText(path));
		var entries = Catalog().List().Where(e => e.Id == "basic-task").ToList();
		Assert.Equal(
			[(WorkflowScope.Personal, (WorkflowScope?)null), (WorkflowScope.BuiltIn, WorkflowScope.Personal)],
			entries.Select(e => (e.Scope, e.ShadowedBy)));
	}

	[Fact]
	public void ForkCopiesIntoTheRepositoryFromEitherLessSpecificScope() {
		string comment = "# keep me\n" + Minimal("mine");
		_dir.WriteFile("personal/mine.yaml", comment);
		Assert.Equal(comment, File.ReadAllText(Catalog().Fork("mine", WorkflowScope.Repository)));
		Assert.Equal(_dir.Combine("worktree", ".weavie", "workflows", "spec-driven.yaml"), Catalog().Fork("spec-driven", WorkflowScope.Repository));
	}

	[Fact]
	public void ForkRefusesABrokenWorkflowAndListsItsErrors() {
		_dir.WriteFile("personal/basic-task.yaml", "id: basic-task\ndescription: d\nstages: nope\n");
		var ex = Assert.Throws<WorkflowException>(() => Catalog().Fork("basic-task", WorkflowScope.Repository));
		Assert.Contains("stages", ex.Message, StringComparison.Ordinal);
		Assert.False(Directory.Exists(_dir.Combine("worktree", ".weavie", "workflows")));
	}

	[Theory]
	[InlineData(WorkflowScope.Repository)]
	[InlineData(WorkflowScope.Personal)]
	[InlineData(WorkflowScope.BuiltIn)]
	public void ForkRefusesAnythingButAMoreSpecificScope(WorkflowScope target) {
		_dir.WriteFile("worktree/.weavie/workflows/mine.yaml", Minimal("mine"));
		var ex = Assert.Throws<WorkflowException>(() => Catalog().Fork("mine", target));
		Assert.Contains("mine.yaml", ex.Message, StringComparison.Ordinal);
		Assert.False(File.Exists(_dir.Combine("personal", "mine.yaml")));
		Assert.Equal(Minimal("mine"), File.ReadAllText(_dir.Combine("worktree", ".weavie", "workflows", "mine.yaml")));
	}

	[Fact]
	public void ForkNamesTheWorkflowsWhenTheIdIsUnknown() {
		var ex = Assert.Throws<WorkflowException>(() => Catalog().Fork("missing", WorkflowScope.Personal));
		Assert.Contains("basic-task", ex.Message, StringComparison.Ordinal);
	}

	[Fact]
	public void ForkFailsRatherThanReplaceWhatTheCatalogDoesNotList() {
		string target = _dir.Combine("personal", "basic-task.yaml");
		Directory.CreateDirectory(target);
		var ex = Assert.ThrowsAny<Exception>(() => Catalog().Fork("basic-task", WorkflowScope.Personal));
		Assert.True(ex is IOException or UnauthorizedAccessException, ex.ToString());
		Assert.True(Directory.Exists(target));
	}

	[Fact]
	public void FolderIsWhereTheCatalogReadsEvenBeforeItExists() {
		Assert.Equal(Personal, Catalog().Folder(WorkflowScope.Personal));
		Assert.Equal(_dir.Combine("worktree", ".weavie", "workflows"), Catalog().Folder(WorkflowScope.Repository));
		Assert.Throws<WorkflowException>(() => Catalog().Folder(WorkflowScope.BuiltIn));
	}

	[Fact]
	public void SchemaDescribesTheFieldTable() {
		var schema = JsonNode.Parse(WorkflowSchema.Json)!.AsObject();
		Assert.Equal("Workflow", schema["title"]!.GetValue<string>());
		Assert.Contains("authors may ignore intentional warnings", schema["description"]!.GetValue<string>(), StringComparison.Ordinal);
		Assert.False(schema["additionalProperties"]!.GetValue<bool>());
		Assert.Equal(["id", "description", "stages"], schema["required"]!.AsArray().Select(n => n!.GetValue<string>()));
		Assert.Equal("#/$defs/stage", schema["properties"]!["stages"]!["items"]!["$ref"]!.GetValue<string>());
		var stage = schema["$defs"]!["stage"]!["properties"]!.AsObject();
		Assert.Equal(["id", "if", "foreach", "agent", "role", "context", "run", "stages", "workflow", "outputs", "then"], stage.Select(p => p.Key));
		Assert.Equal(["prompt", "skill", "args"], stage["run"]!["properties"]!.AsObject().Select(p => p.Key));
		Assert.Equal("#/$defs/stage", stage["stages"]!["items"]!["$ref"]!.GetValue<string>());
		var agent = schema["properties"]!["agents"]!["additionalProperties"]!;
		Assert.Equal(["provider", "model", "options"], agent["properties"]!.AsObject().Select(p => p.Key));
		Assert.Equal(["provider"], agent["required"]!.AsArray().Select(n => n!.GetValue<string>()));
		Assert.Equal(["ask", "choices", "limit", "by", "confidence"], stage["then"]!["oneOf"]![1]!["properties"]!.AsObject().Select(p => p.Key));
		string ask = stage["then"]!["oneOf"]![1]!["properties"]!["ask"]!["description"]!.GetValue<string>();
		Assert.Contains("observable criteria, one concern per question", ask, StringComparison.Ordinal);
		Assert.Contains("current text of explicitly referenced files", ask, StringComparison.Ordinal);
		Assert.Equal(ask, stage["if"]!["oneOf"]![0]!["description"]!.GetValue<string>());
	}

	private const string WatchPr = "id: watch\ndescription: d\ninputs: { pr: pr, note: text? }\nstages:\n  - id: w\n    run: { prompt: \"{{inputs.pr}}\" }\n";

	private static string ContinuesIn(string id, string to, string args) =>
		$"id: {id}\ndescription: d\nstages:\n  - id: a\n    run: {{ prompt: go }}\n  - id: h\n    workflow: {{ id: {to}, args: {args} }}\n";

	private WorkflowDiagnostic ContinuationError(string id) {
		var entry = Catalog().List().Single(e => e.Id == id);
		Assert.Null(entry.Definition);
		return Assert.Single(entry.Diagnostics);
	}

	[Fact]
	public void AContinuationToAValidWorkflowWhoseInputsItFillsIsValid() {
		_dir.WriteFile("personal/watch.yaml", WatchPr);
		_dir.WriteFile("personal/task.yaml", ContinuesIn("task", "watch", "{ pr: https://example.com/pull/1 }"));
		Assert.NotNull(Catalog().List().Single(e => e.Id == "task").Definition);
	}

	[Theory]
	[InlineData("nowhere", "{ pr: x }", "stages[1].workflow.id", "no workflow \"nowhere\" exists")]
	[InlineData("watch", "{ pr: x, extra: y }", "stages[1].workflow.args.extra", "workflow \"watch\" declares no input \"extra\"")]
	[InlineData("watch", "{ note: y }", "stages[1].workflow.args", "workflow \"watch\" needs input \"pr\"")]
	[InlineData("broken", "{}", "stages[1].workflow.id", "workflow \"broken\" is invalid: ")]
	public void AContinuationThatCantStartIsReportedAtItsField(string to, string args, string path, string message) {
		_dir.WriteFile("personal/watch.yaml", WatchPr);
		_dir.WriteFile("personal/broken.yaml", "id: broken\ndescription: d\nstages: []\n");
		_dir.WriteFile("personal/task.yaml", ContinuesIn("task", to, args));
		var error = ContinuationError("task");
		Assert.Equal(path, error.Path);
		Assert.Contains(message, error.Message, StringComparison.Ordinal);
		Assert.Contains(message, Assert.Throws<WorkflowException>(() => Catalog().Prepare("task", NoInputs)).Message, StringComparison.Ordinal);
		Assert.Contains(Catalog().Validate("task"), d => d.Message.Contains(message, StringComparison.Ordinal));
	}

	[Fact]
	public void AContinuationChainThatLoopsIsInvalidAndNamesTheLoop() {
		_dir.WriteFile("personal/one.yaml", ContinuesIn("one", "two", "{}"));
		_dir.WriteFile("personal/two.yaml", ContinuesIn("two", "one", "{}"));
		_dir.WriteFile("personal/self.yaml", ContinuesIn("self", "self", "{}"));
		Assert.Contains("the continuations loop: one → two → one", ContinuationError("one").Message, StringComparison.Ordinal);
		Assert.Contains("the continuations loop: one → two → one", ContinuationError("two").Message, StringComparison.Ordinal);
		Assert.Equal("the continuations loop: self → self", ContinuationError("self").Message);
	}

	[Fact]
	public void AContinuationResolvesToTheWinningScope() {
		_dir.WriteFile("personal/watch.yaml", WatchPr);
		_dir.WriteFile("worktree/.weavie/workflows/watch.yaml", Minimal("watch"));
		_dir.WriteFile("personal/task.yaml", ContinuesIn("task", "watch", "{ pr: x }"));
		Assert.Equal("workflow \"watch\" declares no input \"pr\"", ContinuationError("task").Message);
	}

	[Fact]
	public void ProposedTextIsPartOfTheChainItIsCheckedAgainst() {
		_dir.WriteFile("personal/one.yaml", Minimal("one"));
		_dir.WriteFile("personal/two.yaml", ContinuesIn("two", "one", "{}"));
		Assert.Contains(Catalog().ValidateText(ContinuesIn("one", "two", "{}")), d => d.Message.Contains("the continuations loop: one → two → one", StringComparison.Ordinal));
		Assert.Contains(Catalog().ValidateText(ContinuesIn("self", "self", "{}")), d => d.Message == "the continuations loop: self → self");
	}

	[Fact]
	public void ProposedTextChecksItsContinuationsAgainstTheCatalog() {
		_dir.WriteFile("personal/watch.yaml", WatchPr);
		Assert.DoesNotContain(Catalog().ValidateText(ContinuesIn("task", "watch", "{ pr: x }")), d => !d.IsWarning);
		Assert.Contains(Catalog().ValidateText(ContinuesIn("task", "watch", "{}")), d => d.Message == "workflow \"watch\" needs input \"pr\"");
	}

	[Fact]
	public void AWorkflowNeedsAPromptWhenItsChainReadsOneAndIsOfferedByItsOwnInputs() {
		_dir.WriteFile("personal/echo.yaml", "id: echo\ndescription: d\ninputs: { pr: text }\nstages:\n  - id: e\n    run: { prompt: \"{{run.prompt}} {{inputs.pr}}\" }\n");
		_dir.WriteFile("personal/task.yaml", ContinuesIn("task", "echo", "{ pr: x }"));
		var entry = Catalog().List().Single(e => e.Id == "task");
		Assert.True(entry.Definition!.UsesPrompt);
		Assert.True(entry.OfferedForPrompt);
		Assert.Contains("no prompt was given", Assert.Throws<WorkflowException>(() => Catalog().Prepare("task", NoInputs)).Message, StringComparison.Ordinal);
		Assert.Equal(["task", "echo"], entry.Definition.Chain.Select(d => d.Id));
	}
}
