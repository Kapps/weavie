using System.Text.Json;
using Weavie.Core.Workspaces;
using Weavie.TestSupport;
using Xunit;

namespace Weavie.Hosting.Tests;

/// <summary>What a workspace was left on is its own: another folder never opens on its session or machine.</summary>
public sealed class HostCoreWorkspaceRailTests {
	[Fact]
	public async Task AnotherFolderOpensOnItsOwnSessionAndMachine() {
		using var other = new TempDirectory("weavie-other-folder");
		await using var host = await TestHost.StartAsync();
		host.HostEvent("rail", "setSelected", new { backendId = "remote:devbox", slot = "feature" });
		host.HostEvent("rail", "setLastLocation", new { location = "remote:devbox" });
		host.HostEvent("rail", "setPanelWidth", new { width = 412 });

		await host.OpenAsync(new Workspace.Local(other.Path));
		var opened = await RailAsync(host);
		await host.OpenAsync(new Workspace.Local(host.RepoRoot));
		var reopened = await RailAsync(host);

		Assert.Equal(JsonValueKind.Null, opened.GetProperty("selected").ValueKind);
		Assert.Equal("local", opened.GetProperty("lastLocation").GetString());
		Assert.Equal(412, opened.GetProperty("panelWidth").GetInt32());
		Assert.Equal("feature", reopened.GetProperty("selected").GetProperty("slot").GetString());
		Assert.Equal("remote:devbox", reopened.GetProperty("lastLocation").GetString());
	}

	private static async Task<JsonElement> RailAsync(TestHost host) =>
		(await host.HostRequestAsync<JsonElement>("connection", "hello", new { }))
			.GetProperty("home").GetProperty("rail");
}
