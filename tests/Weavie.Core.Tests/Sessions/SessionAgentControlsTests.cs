using System.Text.Json;
using Weavie.Core.Agents;
using Weavie.Core.Configuration;
using Weavie.Core.FileSystem;
using Weavie.Core.Sessions;
using Weavie.Core.Workflows;
using Weavie.TestSupport;
using Weavie.Workflows;
using Xunit;

namespace Weavie.Core.Tests.Sessions;

public sealed class SessionAgentControlsTests : IDisposable {
	private readonly TempDirectory _dir = new();
	private readonly AcpControlStore _saved;
	private readonly WorkflowRoleStore _roles;
	private readonly SettingsStore _settings;
	private readonly AgentControlDefaults _defaults;

	public SessionAgentControlsTests() {
		var files = new InMemoryFileSystem();
		_saved = new AcpControlStore(files, "/config/acp-controls.json");
		_roles = new WorkflowRoleStore(files, "/config/workflow-roles.json");
		_settings = CoreSettings.CreateStore(_dir.Combine("settings.toml"), enableWatcher: false);
		_defaults = new AgentControlDefaults(_saved, _roles);
	}

	public void Dispose() {
		_settings.Dispose();
		_dir.Dispose();
	}

	private static AgentControlAxis Axis(string id, string? category, string value, params string[] options) => new() {
		Id = id,
		Label = id,
		Category = category,
		Kind = "select",
		Value = value,
		ValueLabel = value,
		Options = [.. options.Select(option => new AgentControlOption { Id = option, Label = option })],
	};

	private static AgentControlAxis[] Axes(string model, string effort, string mode) => [
		Axis("llm", "model", model, "alpha", "beta"),
		Axis("effort", "thought_level", effort, "low", "high"),
		Axis("mode", "mode", mode, "default", "plan"),
	];

	private void DefaultRole(string role) => _roles.SetDefault("fake", role);

	private void Role(string provider, string name, string onProvider, string model, string effort) =>
		_roles.Set(provider, new Dictionary<string, WorkflowRoleAgent> { [name] = new(onProvider, model, new Dictionary<string, string> { ["effort"] = effort }) });

	[Fact]
	public void AnUnseededSessionStartsOnTheSavedDefaultsUnderTheDefaultRoleWithTheModelOnTheAgentsOwnAxis() {
		_saved.Set("fake", "mode", "plan");
		_saved.Set("fake", "effort", "low");
		Role("fake", "builder", "fake", "beta", "high");
		DefaultRole("builder");
		var controls = new SessionAgentControls("fake", null, AgentSeed.Default, _defaults);

		var targets = controls.Restore();

		Assert.Equal(
			new Dictionary<string, string> { ["mode"] = "plan", ["effort"] = "high", ["llm"] = "beta" },
			targets.For(Axes("alpha", "low", "default")));
		Assert.Null(controls.Saved);
	}

	[Fact]
	public void ASessionStartedOnAModelTakesItOverTheSavedDefaultsWithNoRole() {
		_saved.Set("fake", "effort", "low");
		Role("fake", "builder", "fake", "alpha", "high");
		DefaultRole("builder");
		var controls = new SessionAgentControls("fake", null, AgentSeed.OnModel("beta"), _defaults);

		Assert.Equal(
			new Dictionary<string, string> { ["effort"] = "low", ["llm"] = "beta" },
			controls.Restore().For(Axes("alpha", "high", "default")));
		controls.Restored(Axes("alpha", "high", "default"), Axes("beta", "low", "default"), []);
		Assert.Equal((null, "beta"), (controls.Saved!.Role, controls.Saved.Values["llm"]));
	}

	[Fact]
	public void SeedingSnapshotsEveryControlOnceAndARoleThatRunsElsewhereNamesNone() {
		Role("fake", "reviewer", "other", "gamma", "high");
		var elsewhere = new SessionAgentControls("fake", null, AgentSeed.OnRole("reviewer"), _defaults);
		Role("fake", "builder", "fake", "beta", "high");
		var controls = new SessionAgentControls("fake", null, AgentSeed.OnRole("builder"), _defaults);
		int changes = 0;
		controls.Changed += () => changes++;

		elsewhere.Restored(Axes("alpha", "low", "default"), Axes("alpha", "low", "default"), []);
		controls.Restored(Axes("alpha", "low", "default"), Axes("beta", "high", "default"), []);
		controls.Restored(Axes("alpha", "low", "default"), Axes("alpha", "low", "plan"), []);

		Assert.Null(elsewhere.Saved!.Role);
		var saved = controls.Saved!;
		Assert.Equal(("fake", "builder", 1), (saved.Provider, saved.Role, changes));
		Assert.Equal(new Dictionary<string, string> { ["llm"] = "beta", ["effort"] = "high", ["mode"] = "default" }, saved.Stock);
		Assert.Equal(saved.Stock, saved.Values);
	}

	[Fact]
	public void AnAxisAStageHoldsSeedsFromTheSessionsOwnValueNotTheStages() {
		Role("fake", "builder", "fake", "beta", "high");
		_saved.Set("fake", "effort", "gone");
		var controls = new SessionAgentControls("fake", null, AgentSeed.Default, _defaults);

		controls.Restored(Axes("alpha", "low", "default"), Axes("beta", "high", "default"), ["llm", "effort"]);

		// No default role, so the model is what the agent opened on; a saved effort it no longer offers is too.
		Assert.Equal(new Dictionary<string, string> { ["llm"] = "alpha", ["effort"] = "low", ["mode"] = "default" }, controls.Saved!.Values);
	}

	[Fact]
	public void APickReadsEveryOwnedValueAgainButNeverAHeldOne() {
		var controls = new SessionAgentControls("fake", null, AgentSeed.Default, _defaults);
		controls.Restored(Axes("alpha", "high", "default"), Axes("alpha", "high", "default"), []);

		// The new model moved the effort; the mode shows a stage's value and is not the session's.
		controls.Picked("llm", Axes("beta", "low", "plan"), ["mode"]);

		var saved = controls.Saved!;
		Assert.Equal(new Dictionary<string, string> { ["llm"] = "beta", ["effort"] = "low", ["mode"] = "default" }, saved.Values);
		Assert.Equal("alpha", saved.Stock["llm"]);
	}

	[Fact]
	public void ApplyingARoleRestocksWhatARoleSetsAndLeavesTheModeAlone() {
		var controls = new SessionAgentControls("fake", null, AgentSeed.Default, _defaults);
		controls.Restored(Axes("alpha", "low", "default"), Axes("alpha", "low", "default"), []);

		controls.Applied("cheap", Axes("beta", "high", "plan"));

		var saved = controls.Saved!;
		Assert.Equal("cheap", saved.Role);
		Assert.Equal(new Dictionary<string, string> { ["llm"] = "beta", ["effort"] = "high", ["mode"] = "default" }, saved.Stock);
		Assert.Equal(saved.Stock, saved.Values);
	}

	[Fact]
	public void ADroppedValueLeavesOnlyThatSessionAndAnotherProvidersRecordReadsAsNone() {
		var controls = new SessionAgentControls("fake", null, AgentSeed.Default, _defaults);
		controls.Restored(Axes("alpha", "low", "default"), Axes("alpha", "low", "default"), []);

		controls.Dropped("effort", "high");
		Assert.Equal("low", controls.Saved!.Values["effort"]);
		controls.Dropped("effort", "low");
		Assert.False(controls.Saved!.Values.ContainsKey("effort"));

		var moved = new SessionAgentControls("other", controls.Saved, AgentSeed.OnRole("builder"), _defaults);
		Assert.Null(moved.Saved);
		Assert.Equal("builder", moved.Seed.Role);
		controls.Reseed(AgentSeed.OnRole("cheap"));
		Assert.Equal((null, "cheap"), (controls.Saved, controls.Seed.Role));
	}

	[Fact]
	public void MakingADefaultSavesTheValuesAndTheRoleOfThatProviderAlone() {
		Role("fake", "builder", "fake", "beta", "high");
		Role("other", "builder", "other", "gamma", "low");
		Role("other", "cheap", "other", "delta", "low");
		_roles.SetDefault("other", "cheap");

		_defaults.Set("fake", new Dictionary<string, string> { ["mode"] = "plan" }, "builder");

		Assert.Equal(("builder", "cheap"), (_defaults.DefaultRole("fake"), _defaults.DefaultRole("other")));
		Assert.Equal(("beta", "plan", "high"), (_defaults.Resolve("fake").Model, _defaults.Resolve("fake").Values["mode"], _defaults.Resolve("fake").Values["effort"]));
		Assert.Equal("delta", _defaults.Resolve("other").Model);
		Assert.Throws<WorkflowException>(() => _roles.SetDefault("fake", "never-saved"));
		_roles.Clear("other", "cheap");
		Assert.Null(_defaults.DefaultRole("other"));
	}

	[Fact]
	public void TheRecordSurvivesTheSessionStore() {
		var files = new InMemoryFileSystem();
		var store = new SessionStore(files, "/config/sessions.json");
		var record = new SessionAgentControlsRecord {
			Provider = "fake",
			Role = "builder",
			Stock = new() { ["llm"] = "alpha" },
			Values = new() { ["llm"] = "beta" },
		};
		store.Save([new SessionDescriptor {
			Id = new SessionId("s"), Label = "s", LastActiveAt = null, Unseen = false, WorktreePath = "/w", Loaded = false,
			AgentProviderId = "fake", AgentControls = record, EditorSession = Weavie.Core.Editor.EditorSession.Empty, ShellTerminals = [],
		}]);

		var loaded = Assert.Single(new SessionStore(files, "/config/sessions.json").Items).AgentControls!;

		Assert.Equal(("fake", "builder", "alpha", "beta"), (loaded.Provider, loaded.Role, loaded.Stock["llm"], loaded.Values["llm"]));
	}
}
