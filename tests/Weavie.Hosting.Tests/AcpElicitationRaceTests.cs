using Weavie.Core.Agents;
using Weavie.Core.Sessions;
using Xunit;

namespace Weavie.Hosting.Tests;

public sealed class AcpElicitationRaceTests {
	[Fact]
	public async Task QuestionPrecedesSubsequentWorkWhileItsAnswerIsPending() {
		await using var fixture = AcpAgentSessionFixture.Create(allowAllPermissions: false, persistedSessionId: null);
		await fixture.StartAsync();
		fixture.Submit("input-with-parallel-tool");
		var tool = await fixture.WaitForMessageAsync(message => message.Type == "item-started" && message.ItemId == "tool:completed-command");
		var request = Assert.Single(fixture.Messages.TakeWhile(message => message != tool), message => message.Type == "input-requested");
		fixture.Session.ResolveInput(request.RequestId!, "accept", new Dictionary<string, IReadOnlyList<string>> { ["choice"] = ["one"] });
		await fixture.WaitForMessageAsync(message => message.Type == "turn-completed");
	}

	[Fact]
	public async Task CancellationArrivingWhileTheInputCardPublishesSettlesTheRequest() {
		await using var fixture = AcpAgentSessionFixture.Create(allowAllPermissions: false, persistedSessionId: null);
		await fixture.StartAsync();
		var publishing = fixture.Events.BlockNext<AgentInputRequested>();

		fixture.Submit("input-cancel-race");
		try {
			await publishing.Entered.WaitAsync(TimeSpan.FromSeconds(10));
			await File.WriteAllTextAsync(Path.Combine(fixture.Workspace, "input-publishing"), string.Empty);
			await AcpLiveReplacementTests.WaitForFileAsync(fixture.Workspace, "input-cancel-sent", string.Empty);
		} finally {
			publishing.Release();
		}

		var resolved = await fixture.WaitForMessageAsync(message => message.Type == "input-resolved");
		Assert.Equal("cancelled", resolved.Status);
		await fixture.WaitForMessageAsync(message => message.Text == "input cancel race settled");
		await fixture.WaitForMessageAsync(message => message.Type == "turn-completed" && message.TurnId == "1");
		Assert.Equal(SessionStatus.Idle, fixture.Events.Status.Status);
	}
}
