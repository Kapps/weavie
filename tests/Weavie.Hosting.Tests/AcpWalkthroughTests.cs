using Weavie.Core.Agents;
using Weavie.Core.FileSystem;
using Xunit;

namespace Weavie.Hosting.Tests;

/// <summary>A walkthrough is a block whose cited code Weavie keeps; questions about it are anchored side conversations.</summary>
public sealed class AcpWalkthroughTests {
	private const string Code = "class A {\n\tint b;\n}\n";
	private const string Publish = """{"id":"a","title":"How A works","problem":"p","gist":"g","stops":[{"id":"one","name":"One","title":"T","lead":"l","code":[{"path":"A.cs","from":1,"to":3,"notes":[{"line":2,"token":"int b","text":"a field"}]}]}]}""";

	[Theory]
	[InlineData("claude")]
	[InlineData("codex")]
	public async Task PublishBecomesAWalkthroughRow_AndItsCodeIsKept(string relay) {
		await using var fixture = await AcpAgentSessionFixture.StartedAsync();
		File.WriteAllText(Path.Combine(fixture.Workspace, "A.cs"), Code);

		await fixture.TurnAsync($"block:{relay}:publishWalkthrough:{Publish}", 1);

		var row = Assert.Single(fixture.Rows(), message => message.ItemId == "tool:block-call-1");
		Assert.Equal(("item-completed", "block", "walkthrough", "How A works", "a"), (row.Type, row.ItemType, row.Category, row.Summary, row.BlockId));
		var walkthrough = fixture.Session.Output.Block("fake", null, "a")!.Walkthrough!;
		Assert.Equal(Code, fixture.Session.Source(null, "a", walkthrough.Files[0].Before));
	}

	[Fact]
	public async Task AnUpdateRetractsItsRow_AndKeepsTheFirstAndLatestCopies() {
		await using var fixture = await AcpAgentSessionFixture.StartedAsync();
		string path = Path.Combine(fixture.Workspace, "A.cs");
		File.WriteAllText(path, Code);
		await fixture.TurnAsync($"block:claude:publishWalkthrough:{Publish}", 1);
		string edited = Code.Replace("int b", "long b", StringComparison.Ordinal);
		File.WriteAllText(path, edited);

		await fixture.TurnAsync("""block:codex:updateWalkthrough:{"id":"a","change":"b is a long.","stops":[{"id":"one","effect":"changed","note":"Was an int.","code":[{"path":"A.cs","from":1,"to":3,"notes":[{"line":2,"token":"long b","text":"a wider field"}]}]}]}""", 2);

		var walkthrough = fixture.Session.Output.Block("fake", null, "a")!.Walkthrough!;
		Assert.Equal(("changed", null), (walkthrough.Stops[0].Effect, walkthrough.Stops[0].Code[0].Notes![0].Was));
		var file = Assert.Single(walkthrough.Files);
		Assert.Equal((Code, edited), (fixture.Session.Source(null, "a", file.Before), fixture.Session.Source(null, "a", file.After!)));
		Assert.Equal("item-retracted", Assert.Single(fixture.Session.Output.ReadHistory(null, null).Messages, record => record.Message.ItemId == "tool:block-call-2").Message.Type);
		Assert.DoesNotContain(fixture.Messages, message => message.Type == "notice");
	}

	[Fact]
	public async Task StoppingAnOpeningRequestAllowsOneFreshAttemptToPublishInTheSameCard() {
		await using var fixture = await AcpAgentSessionFixture.StartedAsync();
		File.WriteAllText(Path.Combine(fixture.Workspace, "A.cs"), Code);
		File.WriteAllText(Path.Combine(fixture.Workspace, "hold-open"), "");
		var ask = AgentTurnSubmission.Prompt($"block:claude:publishWalkthrough:{Publish}") with { WalkthroughTopic = "Fields" };
		fixture.Session.AskAside(fork: false, ask);
		var request = await fixture.WaitForMessageAsync(message => message.Type == "side-conversation-started");
		string id = request.ConversationId!;
		Assert.Equal(("walkthrough", "Fields", ask.Text), (request.Category, request.Summary, request.Text));
		await Wait.UntilAsync(() => File.Exists(Path.Combine(fixture.Workspace, "open-started")));
		fixture.Session.StopAside(id);
		await fixture.WaitForMessageAsync(message => message.ConversationId == id && message.Status == "cancelled");
		File.WriteAllText(Path.Combine(fixture.Workspace, "release-open"), "");

		File.WriteAllText(Path.Combine(fixture.Workspace, "hold-block"), "");
		fixture.Session.RetryWalkthrough(id);
		await Wait.UntilAsync(() => File.Exists(Path.Combine(fixture.Workspace, "block-started")));
		fixture.Session.RetryWalkthrough(id);
		File.WriteAllText(Path.Combine(fixture.Workspace, "release-block"), "");
		await fixture.WaitForMessageAsync(message => message.ConversationId == id && message.BlockId == "a");
		Assert.Equal("How A works", fixture.Session.Output.Block("fake", id, "a")!.Title);
		Assert.Equal(2, fixture.Rows().Count(message => message.Type == "side-conversation-started" && message.ConversationId == id));
		Assert.Throws<InvalidOperationException>(() => fixture.Session.RetryWalkthrough(id));
	}

	[Fact]
	public async Task RetryAfterCancelledSignInCreatesANewAuthenticationRequestOnTheSameCard() {
		await using var fixture = AcpAgentSessionFixture.CreateTerminalAuthenticationAdapter();
		string signedIn = Path.Combine(fixture.Workspace, "terminal-authenticated");
		File.WriteAllText(signedIn, "");
		await fixture.StartAsync();
		File.Delete(signedIn);
		fixture.Session.AskAside(fork: false, AgentTurnSubmission.Prompt("Explain fields") with { WalkthroughTopic = "Fields" });
		var first = await fixture.WaitForMessageAsync(message => message.Type == "authentication-requested");
		string card = Assert.IsType<string>(first.ConversationId);
		fixture.Session.StopAside(card);
		await fixture.WaitForMessageAsync(message => message.Type == "authentication-resolved" && message.RequestId == first.RequestId && message.Status == "cancelled");

		fixture.Session.RetryWalkthrough(card);
		var next = await fixture.WaitForMessageAsync(message => message.Type == "authentication-requested" && message.RequestId != first.RequestId);
		Assert.Equal(card, next.ConversationId);
		Assert.NotEqual(first.ItemId, next.ItemId);
		Assert.DoesNotContain(fixture.Rows(), message => message.Type == "authentication-resolved" && message.RequestId == next.RequestId);
	}

	[Fact]
	public async Task AQuestionAskedFromAWalkthroughCarriesItsAnchor() {
		await using var fixture = AcpAgentSessionFixture.Create(allowAllPermissions: true, persistedSessionId: null);
		await fixture.StartAsync();
		File.WriteAllText(Path.Combine(fixture.Workspace, "A.cs"), Code);
		await fixture.TurnAsync($"block:claude:publishWalkthrough:{Publish}", 1);

		var anchor = new AgentAnchor(null, null, "a", "one/code/0/2", "int b", "ask-1");
		fixture.Session.AskAside(fork: true, AgentTurnSubmission.Prompt("Why a field?") with { Anchor = anchor });

		var started = await fixture.WaitForMessageAsync(message => message.Type == "side-conversation-started");
		Assert.Equal((anchor, "Why a field?"), (started.Anchor, started.Text));
		Assert.Contains(fixture.Sessions.ReadMessages("fake", fixture.Workspace), message => message.Type == "side-conversation-started" && message.Anchor == anchor);
		Assert.Equal("That walkthrough is no longer shown.", Assert.Throws<InvalidOperationException>(() =>
			fixture.Session.AskAside(fork: true, AgentTurnSubmission.Prompt("Why?") with { Anchor = new(null, null, "gone", "problem", "x", "ask-2") })).Message);
		Assert.Throws<ArgumentException>(() =>
			fixture.Session.AskAside(fork: true, AgentTurnSubmission.Prompt("Why?") with { Anchor = new("A.cs", null, null, "1:1-1:5", "x", "ask-3") }));
	}

	[Fact]
	public async Task AQuestionCanBeAskedAboutAWalkthroughASideConversationPublished() {
		await using var fixture = AcpAgentSessionFixture.Create(allowAllPermissions: true, persistedSessionId: null);
		await fixture.StartAsync();
		File.WriteAllText(Path.Combine(fixture.Workspace, "A.cs"), Code);
		fixture.AskAside($"block:claude:publishWalkthrough:{Publish}");
		var row = await fixture.WaitForMessageAsync(message => message.Category == "walkthrough" && message.ConversationId is not null);

		fixture.Session.AskAside(fork: true, AgentTurnSubmission.Prompt("Why?") with { Anchor = new(null, row.ConversationId, "a", "gist", "g", "ask-1") });

		await fixture.WaitForMessageAsync(message => message.Type == "side-conversation-started" && message.Anchor?.ConversationId == row.ConversationId);
	}

	[Fact]
	public async Task StopAsideStopsOnlyThatSideConversation() {
		await using var fixture = AcpAgentSessionFixture.Create(allowAllPermissions: true, persistedSessionId: null);
		await fixture.StartAsync();
		fixture.Submit("hold");
		await fixture.WaitForHeldToolAsync(message => message.ConversationId is null);
		fixture.AskAside("hold");
		var side = await fixture.WaitForHeldToolAsync(message => message.ConversationId is not null);

		fixture.Session.StopAside(side.ConversationId!);

		await fixture.WaitForMessageAsync(message => message.Type == "turn-completed" && message.ConversationId == side.ConversationId && message.Status == "cancelled");
		Assert.DoesNotContain(fixture.Messages, message => message.Type == "turn-completed" && message.ConversationId is null);
		fixture.Session.StopAside(side.ConversationId!);
		fixture.Session.StopAside("missing");
	}

	[Fact]
	public async Task StopAsideWhileItOpensStopsItsPromptAndLeavesItReplyable() {
		await using var fixture = AcpAgentSessionFixture.Create(allowAllPermissions: true, persistedSessionId: null);
		await fixture.StartAsync();
		File.WriteAllText(Path.Combine(fixture.Workspace, "hold-open"), string.Empty);
		fixture.AskAside("hold");
		string side = (await fixture.WaitForMessageAsync(message => message.Type == "side-conversation-started")).ConversationId!;
		await AcpLiveReplacementTests.WaitForFileAsync(fixture.Workspace, "open-started", string.Empty);

		fixture.Session.StopAside(side);
		await fixture.WaitForMessageAsync(message => message.Type == "turn-completed" && message.ConversationId == side && message.Status == "cancelled");
		File.WriteAllText(Path.Combine(fixture.Workspace, "release-open"), string.Empty);
		fixture.ReplyAside(side, "after stop");

		await fixture.WaitForMessageAsync(message => message.ConversationId == side && message.Text == "echo: after stop");
		Assert.DoesNotContain(fixture.Messages, message => message.Type is "error" or "side-conversation-failed");
		Assert.DoesNotContain(File.ReadAllLines(Path.Combine(fixture.FakeAcpStateDirectory, "prompts.log")), line => line.EndsWith(":hold", StringComparison.Ordinal));
	}

	[Fact]
	public async Task AConceptCannotStartTwoWalkthroughsWhileGeneratingAndCanRetryAfterStop() {
		await using var fixture = await AcpAgentSessionFixture.StartedAsync();
		var ask = AgentTurnSubmission.Prompt("hold") with { ReviewConceptId = "module" };
		fixture.Session.AskAside(fork: false, ask);
		Assert.Throws<InvalidOperationException>(() => fixture.Session.AskAside(fork: false, ask));
		var held = await fixture.WaitForHeldToolAsync(row => row.ConversationId is not null);
		fixture.Session.StopAside(held.ConversationId!);
		await fixture.WaitForMessageAsync(row => row.Type == "turn-completed" && row.Status == "cancelled");
		fixture.Session.AskAside(fork: false, AgentTurnSubmission.Prompt("again") with { ReviewConceptId = "module" });
		var retry = await fixture.WaitForMessageAsync(row => row.Type == "side-conversation-started"
			&& row.ReviewConceptId == "module" && row.ConversationId != held.ConversationId);
		await fixture.WaitForMessageAsync(row => row.Type == "turn-completed" && row.ConversationId == retry.ConversationId);
	}

	[Fact]
	public async Task AWalkthroughsCodeLeavesWithIt_OnClearAndRewind_AndComesBackOnRestore() {
		await using var fixture = await AcpAgentSessionFixture.StartedAsync();
		File.WriteAllText(Path.Combine(fixture.Workspace, "A.cs"), Code);
		await fixture.TurnAsync($"block:claude:publishWalkthrough:{Publish}", 1);
		string hash = fixture.Session.Output.Block("fake", null, "a")!.Walkthrough!.Files[0].Before;

		fixture.Session.Restore();
		Assert.Equal(Code, fixture.Session.Source(null, "a", hash));
		fixture.Session.SetCardCollapsed(new(null, null, "a"), collapsed: true);
		var collapsed = await fixture.WaitForMessageAsync(message => message.Type == "block-collapsed");
		Assert.Equal(("a", "collapsed"), (collapsed.BlockId, collapsed.Status));
		Assert.Throws<InvalidOperationException>(() => fixture.Session.SetCardCollapsed(new(null, null, "gone"), collapsed: true));

		await fixture.TurnAsync("alpha", 2);
		await fixture.WaitForControlsAsync(state => state.Rewindable);
		await fixture.Session.RewindBeforeAsync("1");
		await fixture.WaitForSnapshotAsync();
		Assert.Throws<KeyNotFoundException>(() => fixture.Session.Source(null, "a", hash));

		await fixture.TurnAsync($"block:claude:publishWalkthrough:{Publish}", 1);
		fixture.Session.StartNewConversation();
		await fixture.WaitForMessageAsync(message => message.Type == "transcript-reset");
		Assert.Throws<KeyNotFoundException>(() => fixture.Session.Source(null, "a", hash));
	}

	[Fact]
	public async Task AQuestionsAnchorIsRestoredWithItsRow() {
		await using var fixture = AcpAgentSessionFixture.Create(allowAllPermissions: true, persistedSessionId: null);
		await fixture.StartAsync();
		File.WriteAllText(Path.Combine(fixture.Workspace, "A.cs"), Code);
		await fixture.TurnAsync($"block:claude:publishWalkthrough:{Publish}", 1);
		var anchor = new AgentAnchor(null, null, "a", "gist", "g", "ask-1");
		fixture.Session.AskAside(fork: true, AgentTurnSubmission.Prompt("Why?") with { Anchor = anchor });
		var started = await fixture.WaitForMessageAsync(message => message.Type == "side-conversation-started");
		await fixture.WaitForMessageAsync(message => message.Type == "turn-completed" && message.ConversationId == started.ConversationId);

		fixture.Session.Restore();

		Assert.Contains(fixture.Session.Output.ReadHistory(null, null).Messages, record => record.Message.Anchor == anchor);
	}
}
