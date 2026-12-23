using Weavie.Core.Commands;
using Weavie.Core.Hooks;
using Xunit;
using static Weavie.Hosting.Tests.TestHooks;

namespace Weavie.Hosting.Tests;

public sealed class HostCoreSessionRenameTests {
	private const string Branch = "feature/front-door";

	[Fact]
	public async Task ANameOutlivesTheBackendAndTheHost_UntilABlankOneGoesBackToTheBranch() {
		await using var host = await TestHost.StartAsync();
		Assert.True((await host.CreateSessionAsync(Branch)).Ok);
		AssertCalled(host, Branch, "front door");

		await RenameAsync(host, "Reception");
		AssertCalled(host, "Reception", "Reception");

		await RunAsync(host, SessionCommands.UnloadSession, new { id = host.SlotId(Branch) });
		AssertCalled(host, "Reception", "Reception");

		await host.RestartAsync();
		AssertCalled(host, "Reception", "Reception");

		await RenameAsync(host, "");
		AssertCalled(host, Branch, "front door");
	}

	[Fact]
	public async Task MessagesAndOtherAgentsUseTheName() {
		await using var host = await TestHost.StartAsync();
		Assert.True((await host.CreateSessionAsync(Branch)).Ok);
		await RenameAsync(host, "Reception");
		var session = host.Session(Branch);

		session.Status.ObserveHook(Hook(HookEventKind.UserPromptSubmit));
		session.Status.ObserveHook(Stop(sessionWillResume: false));

		Assert.Equal("Reception", session.DisplayLabel);
		Assert.Equal("Reception", Assert.Single(host.Bridge.PostedEvents(session.Address, "attention", "raised")).GetProperty("label").GetString());
		var peers = await host.WorkspaceSession.Peers.ListAsync(includeSides: false, CancellationToken.None);
		Assert.Equal("Reception", peers.Single(peer => peer.Id == session.SlotId).Title);
	}

	[Fact]
	public async Task RenameNeedsASessionThatExistsAndAName() {
		await using var host = await TestHost.StartAsync();

		var unknown = await host.InvokeCommandAsync(
			host.WorkspaceSession.SlotId, SessionCommands.RenameSession, new { id = "gone", name = "Reception" }, CancellationToken.None);
		var unnamed = await host.InvokeCommandAsync(
			host.WorkspaceSession.SlotId, SessionCommands.RenameSession, new { }, CancellationToken.None);

		Assert.Contains("No session has id 'gone'", unknown.Error, StringComparison.Ordinal);
		Assert.Contains("needs a 'name'", unnamed.Error, StringComparison.Ordinal);
	}

	private static Task RenameAsync(TestHost host, string name) =>
		RunAsync(host, SessionCommands.RenameSession, new { id = host.SlotId(Branch), name });

	private static async Task RunAsync(TestHost host, string command, object args) {
		var result = await host.InvokeCommandAsync(host.WorkspaceSession.SlotId, command, args, CancellationToken.None);
		Assert.True(result.Ok, result.Error);
	}

	private static void AssertCalled(TestHost host, string label, string title) {
		var entry = host.CatalogEntry(Branch);
		Assert.Equal(
			(label, title, "front door"),
			(entry.GetProperty("label").GetString(), entry.GetProperty("title").GetString(), entry.GetProperty("branchTitle").GetString()));
	}
}
