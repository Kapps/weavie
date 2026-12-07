using Weavie.Core.Mcp;
using Weavie.Core.Scripts;
using Weavie.Scripts;
using Weavie.TestSupport;
using Xunit;

namespace Weavie.Core.Tests.Mcp;

/// <summary>
/// The host-identity block included in embedded-agent guidance: a managed worker reports the build it actually loaded.
/// </summary>
public sealed class HostRuntimeInfoTests : IDisposable {
	private readonly TempDirectory _dir = new();

	public void Dispose() => _dir.Dispose();

	private ScriptLibrary Library => new(DiskScriptLibraryFiles.Instance, _dir.Combine("personal"), _dir.Combine("repository"));

	[Fact]
	public void Resolve_ManagedWorker_ReportsItsLoadedBuild() {
		string workerDir = Path.Combine(Path.GetTempPath(), "wv", "versions", "30", "worker");
		var info = HostRuntimeInfo.Resolve(HostTransport.Remote, workerDir, devVersion: "0.1.247");
		Assert.Equal(HostTransport.Remote, info.Transport);
		Assert.True(info.Managed);
		Assert.Equal("30", info.Build);
	}

	[Fact]
	public void Resolve_UnmanagedHost_ReportsTheDevVersion() {
		var info = HostRuntimeInfo.Resolve(HostTransport.Local, Path.GetTempPath(), devVersion: "0.1.247");
		Assert.False(info.Managed);
		Assert.Equal("0.1.247", info.Build);
	}

	[Fact]
	public void Compose_RemoteManaged_StartsWithAppendixAndDescribesTheWorker() {
		string text = EmbeddedAgentGuidance.Compose(new HostRuntimeInfo(HostTransport.Remote, Managed: true, "114"), Library);
		Assert.StartsWith(EmbeddedAgentGuidance.Instructions, text, StringComparison.Ordinal);
		Assert.Contains("## Host runtime", text, StringComparison.Ordinal);
		Assert.Contains("remote (network-exposed worker)", text, StringComparison.Ordinal);
		Assert.Contains("114 (runner-managed worker)", text, StringComparison.Ordinal);
	}

	[Fact]
	public void Compose_LocalDev_DescribesALocalDevBuild() {
		string text = EmbeddedAgentGuidance.Compose(new HostRuntimeInfo(HostTransport.Local, Managed: false, "0.1.247"), Library);
		Assert.Contains("local (loopback only)", text, StringComparison.Ordinal);
		Assert.Contains("0.1.247 (local dev build)", text, StringComparison.Ordinal);
	}

	[Fact]
	public void Compose_ForTerminalClaude_LeavesOutWhatThePaneDraws() => Assert.DoesNotContain(
		EmbeddedAgentGuidance.PaneInstructions,
		EmbeddedAgentGuidance.Compose(new HostRuntimeInfo(HostTransport.Local, Managed: false, "0.1.247"), Library),
		StringComparison.Ordinal);

	[Fact]
	public void GuidanceFindsWorkflowsThroughTheirTool() =>
		Assert.Contains("Find workflows through `mcp__weavie__listWorkflows`", EmbeddedAgentGuidance.Instructions, StringComparison.Ordinal);
}
