using Weavie.Core.Agents;
using Weavie.Core.Configuration;
using Weavie.Core.FileSystem;
using Weavie.Core.Sessions;
using Weavie.Core.Workflows;

namespace Weavie.Hosting.Tests;

/// <summary>Provider control defaults for a test, kept under one directory.</summary>
internal static class TestAgentDefaults {
	/// <summary>Defaults whose saved controls, roles and settings all live under <paramref name="directory"/>.</summary>
	public static AgentControlDefaults At(string directory) => Over(
		new AcpControlStore(new LocalFileSystem(), Path.Combine(directory, "acp-controls.json")),
		new WorkflowRoleStore(new LocalFileSystem(), Path.Combine(directory, "workflow-roles.json")),
		CoreSettings.CreateStore(Path.Combine(directory, "agent-defaults-settings.toml"), enableWatcher: false));

	/// <summary>Defaults over the given stores.</summary>
	public static AgentControlDefaults Over(AcpControlStore saved, WorkflowRoleStore roles, SettingsStore settings) => new(saved, roles, settings);
}

/// <summary>The control stores of one session fixture: the provider's saved defaults, its roles, and the session's own values.</summary>
internal sealed record TestSessionControls(AcpControlStore Defaults, WorkflowRoleStore Roles, SessionAgentControls Session);
