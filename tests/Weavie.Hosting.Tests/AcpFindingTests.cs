using System.Text.Json;
using Weavie.Core.Agents;
using Weavie.Core.Configuration;
using Xunit;

namespace Weavie.Hosting.Tests;

/// <summary>A pinned finding is a block shown where it was pinned, and the settings' sentences ride on the user's prompt.</summary>
public sealed class AcpFindingTests {
	private const string Pin = """{"id":"cause","title":"The review opens with no merge check.","detail":"`ReadOperationAsync` has one caller."}""";
	private const string Repin = """{"id":"cause","title":"The review checks for a merge, but too late.","change":"It does check; the check runs after the read."}""";

	[Theory]
	[InlineData("claude")]
	[InlineData("codex")]
	public async Task TheFirstPin_BecomesAFindingRow_ThatWasNeverATool(string relay) {
		await using var fixture = await AcpAgentSessionFixture.StartedAsync();

		await fixture.TurnAsync($"block:{relay}:pinFinding:{Pin}", 1);

		var row = Assert.Single(fixture.Rows(), message => message.ItemId == "tool:block-call-1");
		Assert.Equal(("item-completed", "block", "finding", "The review opens with no merge check.", "cause"),
			(row.Type, row.ItemType, row.Category, row.Summary, row.BlockId));
		Assert.DoesNotContain(fixture.Messages, message => message.ItemId == "tool:block-call-1" && message.ItemType == "tool");
		var block = fixture.Session.Output.Block("fake", null, "cause")!;
		Assert.Equal(("`ReadOperationAsync` has one caller.", null), (block.Finding!.Detail, block.UpdatedAtMs));
		Assert.DoesNotContain(fixture.Rows(), message => message.Type == "notice");
	}

	[Fact]
	public async Task PinningAnIdAgain_ReplacesTheFinding_AndItsRowSaysWhatChanged() {
		await using var fixture = await AcpAgentSessionFixture.StartedAsync();
		await fixture.TurnAsync($"block:claude:pinFinding:{Pin}", 1);

		await fixture.TurnAsync($"block:claude:pinFinding:{Repin}", 2);

		var block = fixture.Session.Output.Block("fake", null, "cause")!;
		Assert.Equal(("The review checks for a merge, but too late.", null), (block.Title, block.Finding!.Detail));
		Assert.NotNull(block.UpdatedAtMs);
		var row = Assert.Single(fixture.Rows(), message => message.ItemId == "tool:block-call-2");
		Assert.Equal(("item-completed", AgentBlockReferences.FindingUpdate, "cause", "It does check; the check runs after the read."),
			(row.Type, row.ItemType, row.BlockId, row.Text));
		var original = Assert.Single(fixture.Rows(), message => message.ItemType == "block");
		Assert.NotEqual(original.FindingRevision, row.FindingRevision);
		Assert.Equal("`ReadOperationAsync` has one caller.", fixture.Session.FindingRevision(null, "cause", original.FindingRevision!).Finding!.Detail);
		Assert.Equal(block.Title, fixture.Session.FindingRevision(null, "cause", row.FindingRevision!).Title);
	}

	[Fact]
	public async Task RefusingACorrectionRestoresTheEarlierPinLiveAndAfterReload() {
		await using var fixture = await AcpAgentSessionFixture.StartedAsync();
		await fixture.TurnAsync($"block:claude:pinFinding:{Pin}", 1);
		await fixture.TurnAsync($"block-refused:first:pinFinding:{Repin}", 2);
		var kept = Assert.Single(fixture.Rows(), message => message.ItemType == "block");
		var dropped = Assert.Single(fixture.Rows(), message => message.ItemType == AgentBlockReferences.FindingUpdate);
		Assert.Equal("item-retracted", dropped.Type);
		Assert.Throws<KeyNotFoundException>(() => fixture.Session.FindingRevision(null, "cause", dropped.FindingRevision!));
		Assert.Equal(kept.Summary, fixture.Session.Output.Block("fake", null, "cause")!.Title);
		fixture.Session.Restore();
		Assert.Equal(kept.Summary, fixture.Session.Output.Block("fake", null, "cause")!.Title);
	}

	[Fact]
	public async Task PinningAnIdAgainWithoutSayingWhatChanged_IsRefused() {
		await using var fixture = await AcpAgentSessionFixture.StartedAsync();
		await fixture.TurnAsync($"block:claude:pinFinding:{Pin}", 1);

		await fixture.TurnAsync("""block:claude:pinFinding:{"id":"cause","title":"Something else."}""", 2);

		var refused = Assert.Single(fixture.Rows(), message => message.ItemId == "tool:block-call-2");
		Assert.Equal("failed", refused.Status);
		Assert.Contains("Say what changed in one sentence", refused.Text, StringComparison.Ordinal);
		Assert.Equal("The review opens with no merge check.", fixture.Session.Output.Block("fake", null, "cause")!.Title);
	}

	[Fact]
	public async Task ParallelPinsOfANewId_PinOnce_AndSayTheSecondWasNotApplied() {
		await using var fixture = await AcpAgentSessionFixture.StartedAsync();

		await fixture.TurnAsync($"block-parallel:claude:pinFinding:{Pin}\n{Repin}", 1);

		Assert.Single(fixture.Rows(), message => message.ItemType == "block");
		Assert.Null(fixture.Session.Output.Block("fake", null, "cause")!.UpdatedAtMs);
		Assert.Single(fixture.Rows(), message => message.Type == "notice"
			&& message.Text == "Finding 'cause' was pinned twice at once, so the second pin was not applied.");
	}

	[Fact]
	public async Task AFindingAndAChart_CannotTakeEachOthersId() {
		await using var fixture = await AcpAgentSessionFixture.StartedAsync();
		await fixture.TurnAsync($"block:claude:pinFinding:{Pin}", 1);

		await fixture.TurnAsync("""block:claude:updateBlock:{"id":"cause","title":"Renamed"}""", 2);

		var refused = Assert.Single(fixture.Rows(), message => message.ItemId == "tool:block-call-2");
		Assert.Equal("failed", refused.Status);
		Assert.Contains("change it with pinFinding", refused.Text, StringComparison.Ordinal);
		Assert.Equal("The review opens with no merge check.", fixture.Session.Output.Block("fake", null, "cause")!.Title);
	}

	[Fact]
	public async Task ASubagentsPin_IsDiscardedWithANotice() {
		await using var fixture = await AcpAgentSessionFixture.StartedAsync();

		await fixture.TurnAsync($"block-subagent:pinFinding:{Pin}", 1);

		await fixture.WaitForMessageAsync(message => message.Type == "notice"
			&& message.Text == "Blocks from subagents are not shown, so finding 'cause' was not pinned.");
		Assert.Null(fixture.Session.Output.Block("fake", null, "cause"));
	}

	[Theory]
	[InlineData(true, false, false, false, AgentPromptPreferences.PinAsk)]
	[InlineData(false, true, false, false, AgentPromptPreferences.Visuals)]
	[InlineData(false, false, true, false, AgentPromptPreferences.AdhdReader)]
	[InlineData(false, false, false, true, AgentPromptPreferences.WalkthroughAsk)]
	[InlineData(true, true, true, true, AgentPromptPreferences.PinAsk + " " + AgentPromptPreferences.WalkthroughAsk + " "
		+ AgentPromptPreferences.PinsAndWalkthrough + " " + AgentPromptPreferences.Visuals + " " + AgentPromptPreferences.AdhdReader)]
	[InlineData(false, false, false, false, "")]
	public async Task APrompt_CarriesTheEnabledSentences_AndTheTranscriptOnlyWhatWasTyped(bool pins, bool visuals, bool reader, bool walkthrough, string expected) {
		await using var fixture = await AcpAgentSessionFixture.StartedAsync();
		Set(fixture, pins, visuals, reader, walkthrough);

		fixture.Submit("preferences");

		string sent = expected.Length == 0 ? "" : $"{expected} {AgentPromptPreferences.EveryPrompt}";
		await fixture.WaitForMessageAsync(message => message.Type == "item-completed" && message.Text == "preferences:" + sent);
		Assert.Equal("preferences", Assert.Single(fixture.Messages, message => message.Type == "user-message").Text);
	}

	[Fact]
	public async Task TheSentences_AreTheirOwnParagraphAfterTheUsersText() {
		await using var fixture = await AcpAgentSessionFixture.StartedAsync();
		Set(fixture, pins: false, visuals: true, reader: false, walkthrough: false);

		await fixture.TurnAsync("compare the options", 1);

		var blocks = AcpPromptAssertions.Blocks(Assert.Single(AcpPromptAssertions.Read(fixture))).ToArray();
		Assert.Equal(("compare the options", $"\n\n{AgentPromptPreferences.Visuals} {AgentPromptPreferences.EveryPrompt}\n\n"),
			(blocks[0].GetProperty("text").GetString(), blocks[1].GetProperty("text").GetString()));
	}

	[Fact]
	public async Task ASideConversation_IsNotAskedToPinOrForAWalkthrough() {
		await using var fixture = await AcpAgentSessionFixture.StartedAsync();
		Set(fixture, pins: true, visuals: true, reader: true, walkthrough: true);

		fixture.AskAside("preferences");

		await fixture.WaitForMessageAsync(message => message.ConversationId is not null && message.Type == "item-completed"
			&& message.Text == "preferences:" + AgentPromptPreferences.Visuals + " " + AgentPromptPreferences.AdhdReader + " "
			+ AgentPromptPreferences.EveryPrompt);
	}

	[Fact]
	public async Task SlashCommandsAndAnotherSessionsMessage_CarryNoSentences() {
		await using var fixture = await AcpAgentSessionFixture.StartedAsync();
		Set(fixture, pins: true, visuals: true, reader: true, walkthrough: true);

		fixture.SubmitCommand("review", "/review focus on tests");
		await fixture.WaitForMessageAsync(message => message.Text == "review command: focus on tests");
		await fixture.WaitForMessageAsync(message => message.Type == "turn-completed");
		fixture.Session.Submit(AgentTurnSubmission.Prompt("ping") with { Origin = new AgentTurnOrigin.Session("feat/other", "Other") });
		await fixture.WaitForMessageAsync(message => message.Type == "item-completed" && message.Text == "echo: ping");
		await fixture.TurnAsync("/a-command-the-agent-does-not-list", 3);

		Assert.Equal(3, AcpPromptAssertions.Read(fixture).Length);
		Assert.DoesNotContain(AcpPromptAssertions.Read(fixture).SelectMany(request => AcpPromptAssertions.Blocks(request).ToArray()), block =>
			block.GetProperty("type").GetString() == "text" && block.GetProperty("text").GetString()!.Contains("ADHD", StringComparison.Ordinal));
	}

	private static void Set(AcpAgentSessionFixture fixture, bool pins, bool visuals, bool reader, bool walkthrough) {
		fixture.Settings.Set(AgentSettings.PinFindings, JsonSerializer.SerializeToElement(pins));
		fixture.Settings.Set(AgentSettings.PreferVisuals, JsonSerializer.SerializeToElement(visuals));
		fixture.Settings.Set(AgentSettings.AdhdReader, JsonSerializer.SerializeToElement(reader));
		fixture.Settings.Set(AgentSettings.WalkthroughBeforeEditing, JsonSerializer.SerializeToElement(walkthrough));
	}
}
