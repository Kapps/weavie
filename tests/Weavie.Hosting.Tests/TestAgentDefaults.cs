using Weavie.Core.Agents;
using Weavie.Core.FileSystem;
using Weavie.Core.Sessions;
using Weavie.Core.Workflows;

namespace Weavie.Hosting.Tests;

/// <summary>Provider control defaults for a test, kept under one directory.</summary>
internal static class TestAgentDefaults {
	/// <summary>Defaults whose saved controls, roles and settings all live under <paramref name="directory"/>.</summary>
	public static AgentControlDefaults At(string directory) => new(new WorkflowRoleStore(new LocalFileSystem(),
		Path.Combine(directory, "workflow-roles.json"), Path.Combine(directory, "acp-controls.json")));
}

internal sealed record TestSessionControls(WorkflowRoleStore Roles, SessionAgentControls Session);
