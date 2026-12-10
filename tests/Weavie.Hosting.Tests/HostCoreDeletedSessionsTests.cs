using System.Text.Json;
using Weavie.Core.Commands;
using Weavie.Core.Sessions;
using Xunit;

namespace Weavie.Hosting.Tests;

/// <summary>Every session delete is recorded with who made it and why, and a new session on its branch can reopen its conversation.</summary>
[Collection(TestCollections.HostIntegration)]
public sealed class HostCoreDeletedSessionsTests {
	[Fact]
	public async Task AnAgentsDeleteRecordsItsSessionAndReasonAndAnUnknownIdSaysSo() {
		await using var host = await TestHost.StartAsync();
		Assert.True((await host.CreateSessionAsync("feature")).Ok);
		string id = host.SlotId("feature");
		host.SelectWorkspaceSession();

		Assert.True((await host.DeleteSessionAsync("feature", force: false, classify: false)).Ok);

		var again = await host.DeleteSessionAsync(id, force: false, classify: false);
		Assert.Contains("It was deleted", again.Error, StringComparison.Ordinal);
		Assert.Contains(
			"': test cleanup; its branch 'feature' was kept",
			again.Error, StringComparison.Ordinal);
	}

	[Fact]
	public async Task AnAgentMustSayWhyAndARefusedDeleteRecordsNothing() {
		await using var host = await TestHost.StartAsync();
		Assert.True((await host.CreateSessionAsync("feature")).Ok);
		string id = host.SlotId("feature");

		var unexplained = await host.InvokeCommandAsync(host.WorkspaceSession.SlotId, SessionCommands.DeleteSession, new { id }, CancellationToken.None);

		Assert.Contains("Say why with 'reason'", unexplained.Error, StringComparison.Ordinal);
		Assert.Contains("feature", host.SessionLabels);
	}

	[Fact]
	public async Task ThePagesDeleteIsTheUsers() {
		await using var host = await TestHost.StartAsync();
		Assert.True((await host.CreateSessionAsync("feature")).Ok);
		string id = host.SlotId("feature");
		host.SelectWorkspaceSession();

		var deleted = await host.HostRequestAsync<JsonElement>("sessions", "invoke", new { id = SessionCommands.DeleteSession, args = new { id } });
		Assert.True(deleted.GetProperty("ok").GetBoolean());

		var again = await host.DeleteSessionAsync(id, force: false, classify: false);
		Assert.Contains("by the user; its branch 'feature' was kept", again.Error, StringComparison.Ordinal);
	}

	[Fact]
	public async Task ANewSessionOnTheBranchReopensTheDeletedConversationOnlyWhenAsked() {
		await using var host = await TestHost.StartAsync();
		Assert.True((await host.CreateSessionAsync("feature")).Ok);
		var slot = host.Core.SlotForTest("feature")!;
		var provider = host.AgentProviders.RequireAvailable(slot.AgentProviderId);
		provider.SetConversation(slot.WorktreePath, "conversation-1");
		host.SelectWorkspaceSession();
		Assert.True((await host.DeleteSessionAsync("feature", force: false, classify: false)).Ok);
		provider.SetConversation(slot.WorktreePath, null);

		var refused = await host.CreateSessionAsync(new NewSessionRequest { Branch = "feature", Resume = true });
		Assert.Contains("'resume' needs 'existing'", refused.Error, StringComparison.Ordinal);

		Assert.True((await host.CreateSessionAsync(new NewSessionRequest { Branch = "feature", Existing = true, Resume = true })).Ok);
		Assert.Equal("conversation-1", provider.ConversationId(host.Core.SlotForTest("feature")!.WorktreePath));
	}
}
