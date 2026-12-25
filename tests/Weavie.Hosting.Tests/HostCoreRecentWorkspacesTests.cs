using Weavie.Core.Workspaces;
using Xunit;

namespace Weavie.Hosting.Tests;

public sealed class HostCoreRecentWorkspacesTests {
	[Fact]
	public async Task Changed_PushesCurrentRecentsToExistingPage() {
		await using var host = await TestHost.StartAsync();

		var remote = new Workspace.Remote("devbox", "/srv/api", null);
		host.Platform.SetRecents(remote, new Workspace.Local(host.RepoRoot));

		var pushed = Assert.Single(host.Bridge.PostedEvents("recentWorkspaces", "changed"));
		Assert.Equal(
			[(remote.Key, "api", "/srv/api", "devbox"), (host.RepoRoot, "repo", host.RepoRoot, null)],
			pushed.GetProperty("recents").EnumerateArray().Select(item => (
				item.GetProperty("key").GetString(),
				item.GetProperty("label").GetString(),
				item.GetProperty("folder").GetString(),
				item.GetProperty("machine").GetString())));
	}
}
