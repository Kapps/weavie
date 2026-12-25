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
	private readonly WorkflowRoleStore _roles;
	private readonly SettingsStore _settings;
	private readonly AgentControlDefaults _defaults;

	public SessionAgentControlsTests() {
		var files = new InMemoryFileSystem();
		_roles = new WorkflowRoleStore(files, "/config/workflow-roles.json");
		_settings = CoreSettings.CreateStore(_dir.Combine("settings.toml"), enableWatcher: false);
		_defaults = new AgentControlDefaults(_roles);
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

	private void DefaultRole(string role) {
		var snapshot = _roles.Snapshot("fake");
		_roles.SetStart("fake", snapshot.Revision, role, snapshot.Start);
	}

	private static void SetDefaults(WorkflowRoleStore store, params (string Id, string Value)[] values) {
		var snapshot = store.Snapshot("fake");
		store.SetStart("fake", snapshot.Revision, snapshot.DefaultRole, new(null, values.ToDictionary(v => v.Id, v => new AgentControlDefault(v.Value, false))));
	}

	private void Role(string provider, string name, string onProvider, string model, string effort) =>
		_roles.Set(provider, new Dictionary<string, WorkflowRoleAgent> { [name] = new(onProvider, model, new Dictionary<string, string> { ["effort"] = effort }) });

	[Fact]
	public void AnUnseededSessionStartsOnTheSavedDefaultsUnderTheDefaultRoleWithTheModelOnTheAgentsOwnAxis() {
		SetDefaults(_roles, ("mode", "plan"), ("effort", "low"));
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
		SetDefaults(_roles, ("effort", "low"));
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
		SetDefaults(_roles, ("effort", "gone"));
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
	public void ADirectDefaultPersistsModelOptionsAndLeavesAccessAndExplicitChoicesAlone() {
		var files = new InMemoryFileSystem();
		const string path = "/config/roles.json";
		var roles = new WorkflowRoleStore(files, path);
		var defaults = new AgentControlDefaults(roles);
		SetDefaults(roles, ("mode", "default"));
		AgentControlAxis[] axes = [.. Axes("beta", "high", "plan"), Axis("fast", "speed", "on", "off", "on"),
			Axis("sandbox", null, "write", "read", "write"), Axis("approvalPolicy", null, "always", "always", "never"),
			Axis("provider-boundary", "other", "write", "write", "read")];
		var choice = defaults.Choice("fake", roles.Snapshot("fake"), null, axes, true);
		roles.SetStart("fake", roles.Snapshot("fake").Revision, choice.Link, choice.ModelSettings());
		var loaded = new WorkflowRoleStore(files, path);
		var restored = new AgentControlDefaults(loaded);

		Assert.Equal("beta · high · fast", loaded.Snapshot("fake").Start.Setup!.Summary);
		Assert.Equal(new Dictionary<string, string> { ["llm"] = "beta", ["effort"] = "high", ["fast"] = "on", ["mode"] = "default" },
			restored.Resolve("fake").For(axes));
		Assert.Equal(["sandbox", "approvalPolicy", "provider-boundary"], choice.Changes.Select(change => change.Axis));
		Assert.Null(restored.Resolve("other").Model);
		var explicitModel = new SessionAgentControls("fake", null, AgentSeed.OnModel("alpha"), restored);
		Assert.Equal("alpha", explicitModel.Restore().Model);
		Assert.DoesNotContain("effort", explicitModel.Restore().Values);
	}

	[Fact]
	public void AnAccessChangingRoleCannotBeLinkedAndLeavingALinkPreservesItsAccess() {
		_roles.Set("fake", new Dictionary<string, WorkflowRoleAgent> {
			["builder"] = new("fake", "beta", new Dictionary<string, string> { ["sandbox"] = "write" }),
		});
		var session = new SessionAgentControlsRecord { Role = "builder", Opened = new() { ["sandbox"] = "read" } };
		AgentControlAxis[] axes = [Axis("llm", "model", "beta", "alpha", "beta"), Axis("sandbox", null, "write", "read", "write")];
		var choice = _defaults.Choice("fake", _roles.Snapshot("fake"), session, axes, false);
		Assert.Null(choice.Link);
		Assert.Empty(choice.ModelSettings().Controls);
		DefaultRole("builder");
		var snapshot = _roles.Snapshot("fake");
		var edited = _defaults.Choice("fake", snapshot, session, axes, true);
		_roles.SetStart("fake", snapshot.Revision, null, edited.ModelSettings());
		Assert.Equal("write", _defaults.Resolve("fake").Values["sandbox"]);
		Assert.Throws<WorkflowException>(() => _roles.SetStart("fake", snapshot.Revision, "builder", AgentStartSettings.Empty));
		Assert.Null(_defaults.DefaultRole("fake"));
	}

	[Fact]
	public void AFailedSaveLeavesThePreviousStarAndPermissionsIntact() {
		string path = _dir.Combine("roles.json");
		var setup = new AgentModelSetup("beta", new Dictionary<string, string>(), "Beta");
		new WorkflowRoleStore(new LocalFileSystem(), path)
			.SetStart("fake", 0, null, new(setup, new Dictionary<string, AgentControlDefault> { ["mode"] = new("default", true) }));
		var store = new WorkflowRoleStore(new AtomicWriteFailureFileSystem(new LocalFileSystem()), path);
		var snapshot = store.Snapshot("fake");
		Assert.Throws<WorkflowException>(() => store.SetStart("fake", snapshot.Revision, null, AgentStartSettings.Empty));
		var after = store.Snapshot("fake");
		Assert.Equal(snapshot.Revision, after.Revision);
		Assert.Equal("beta", after.Start.Setup!.Model);
		Assert.Equal("default", after.Start.Controls["mode"].Value);
	}

	[Fact]
	public void ALinkedReplacementFollowsTheNewModelAndKeepsThePreviousAccess() {
		_roles.Set("fake", new Dictionary<string, WorkflowRoleAgent> {
			["builder"] = new("fake", "alpha", new Dictionary<string, string> { ["approvalPolicy"] = "ask" }),
		});
		DefaultRole("builder");
		var snapshot = _roles.Snapshot("fake");
		AgentControlAxis[] axes = [.. Axes("beta", "high", "plan"), Axis("approvalPolicy", null, "never", "ask", "never")];
		var choice = _defaults.Choice("fake", snapshot, null, axes, true);
		_roles.SaveRole("fake", "builder", true, snapshot.Revision, choice);
		var targets = _defaults.Resolve("fake");
		Assert.Equal(("builder", "beta", "ask"), (_defaults.DefaultRole("fake"), targets.Model, targets.Values["approvalPolicy"]));
		Assert.DoesNotContain("mode", targets.Values);
		Assert.DoesNotContain("approvalPolicy", _roles.Find("fake", "builder")!.Options);
	}

	[Fact]
	public void MakingADefaultSavesTheValuesAndTheRoleOfThatProviderAlone() {
		Role("fake", "builder", "fake", "beta", "high");
		Role("other", "builder", "other", "gamma", "low");
		Role("other", "cheap", "other", "delta", "low");
		_roles.SetStart("other", _roles.Snapshot("other").Revision, "cheap", AgentStartSettings.Empty);

		_roles.SetStart("fake", _roles.Snapshot("fake").Revision, "builder", new(null, new Dictionary<string, AgentControlDefault> { ["mode"] = new("default", true) }));

		Assert.Equal(("builder", "cheap"), (_defaults.DefaultRole("fake"), _defaults.DefaultRole("other")));
		Assert.Equal(("beta", "default", "high"), (_defaults.Resolve("fake").Model, _defaults.Resolve("fake").Values["mode"], _defaults.Resolve("fake").Values["effort"]));
		Assert.Equal("delta", _defaults.Resolve("other").Model);
		Assert.Throws<WorkflowException>(() => DefaultRole("never-saved"));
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
