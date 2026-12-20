using Weavie.Core.Agents;
using Weavie.Core.FileSystem;
using Weavie.Core.Workflows;
using Weavie.TestSupport;
using Weavie.Workflows;
using Xunit;

namespace Weavie.Core.Tests.Workflows;

public sealed class ProviderDefaultsMigrationTests {
	private const string Source = "/config/acp-controls.json";
	private const string Target = "/config/workflow-roles.json";
	private const string Defaults = """{"version":1,"providers":{"fake":{"mode":"ask","effort":"low"},"other":{"model":"alpha"}}}""";

	[Fact]
	public void ImportsEveryProviderOnceWithoutReplacingNewerChoicesOrChangingTheLinkedRole() {
		var files = new InMemoryFileSystem([new(Source, Defaults)]);
		var roles = new WorkflowRoleStore(files, Target);
		roles.Set("fake", new Dictionary<string, WorkflowRoleAgent> {
			["builder"] = new("fake", "beta", new Dictionary<string, string> { ["effort"] = "high" }),
		});
		roles.SetStart("fake", roles.Snapshot("fake").Revision, "builder", AgentStartSettings.Empty);

		var imported = new WorkflowRoleStore(files, Target, Source);
		Assert.False(files.FileExists(Source));
		var snapshot = imported.Snapshot("fake");
		Assert.Equal("ask", snapshot.Start.Values()["mode"]);
		Assert.Equal("low", snapshot.Start.Values()["effort"]);
		Assert.Equal("high", new AgentControlDefaults(imported).Resolve("fake").Values["effort"]);

		var controls = new Dictionary<string, AgentControlDefault>(snapshot.Start.Controls) { ["mode"] = new("read", true) };
		imported.SetStart("fake", snapshot.Revision, "builder", new(null, controls));
		// A crash between the atomic write and removing the source must be safe to resume.
		files.WriteAllText(Source, Defaults);
		var loaded = new WorkflowRoleStore(files, Target, Source);
		Assert.Equal("builder", loaded.Snapshot("fake").DefaultRole);
		Assert.Equal("read", loaded.Snapshot("fake").Start.Values()["mode"]);
		Assert.Equal("alpha", loaded.Snapshot("other").Start.Values()["model"]);
		Assert.False(files.FileExists(Source));
	}

	[Theory]
	[InlineData("{ broken")]
	[InlineData("""{"version":1,"providers":{"fake":{"mode":""}}}""")]
	[InlineData("""{"version":2,"providers":{}}""")]
	public void InvalidDefaultsLeaveBothFilesUntouched(string text) {
		const string roles = """{"version":1,"providers":{}}""";
		var files = new InMemoryFileSystem([new(Source, text), new(Target, roles)]);
		var store = new WorkflowRoleStore(files, Target, Source);
		var error = Assert.Throws<WorkflowException>(() => store.Snapshot("fake"));
		Assert.Contains(Source, error.Message, StringComparison.Ordinal);
		Assert.Equal(text, files.ReadAllText(Source));
		Assert.Equal(roles, files.ReadAllText(Target));
	}

	[Fact]
	public void AnUnreadableRoleStoreStopsTheMoveWithoutOverwritingEitherFile() {
		const string invalid = "{ broken";
		var files = new InMemoryFileSystem([new(Source, Defaults), new(Target, invalid)]);
		var store = new WorkflowRoleStore(files, Target, Source);
		Assert.Throws<WorkflowException>(() => store.Snapshot("fake"));
		Assert.Equal(Defaults, files.ReadAllText(Source));
		Assert.Equal(invalid, files.ReadAllText(Target));
	}

	[Fact]
	public void AFailedWriteKeepsTheSourceForTheNextOpen() {
		using var directory = new TempDirectory();
		string source = directory.Combine("acp-controls.json");
		File.WriteAllText(source, Defaults);
		var store = new WorkflowRoleStore(new LocalFileSystem(), directory.CreateDirectory("roles.json"), source);
		Assert.Throws<WorkflowException>(() => store.Snapshot("fake"));
		Assert.Equal(Defaults, File.ReadAllText(source));
	}
}
