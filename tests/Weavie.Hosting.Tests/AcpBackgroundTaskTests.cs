using System.Text.Json;
using System.Text.Json.Nodes;
using Weavie.Core.Agents;
using Weavie.Core.Sessions;
using Weavie.TestSupport;
using Xunit;
using static Weavie.Hosting.Tests.AcpLiveReplacementTests;

namespace Weavie.Hosting.Tests;

// Background tasks join the root's work: shell tasks are tray items, workflows also journal a card, stops go to the root.
public sealed class AcpBackgroundTaskTests {
	[Fact]
	public async Task NativePaneAdvertisesExactlyItsClientCapabilities() {
		await using var fixture = await AcpAgentSessionFixture.StartedAsync();
		var initialize = JsonNode.Parse(File.ReadAllText(Path.Combine(fixture.FakeAcpStateDirectory, "initialize.json")))!;

		Assert.Equal(
			"""{"auth":{"terminal":true},"fs":{"readTextFile":true,"writeTextFile":true},"plan":{},"subagents":{},"terminal":true,"session":{"configOptions":{"boolean":{}},"notices":{}},"elicitation":{"form":{},"url":{}},"_meta":{"jetbrains":{"air":{"version":1,"capabilities":["nativeSubagentSessions","asyncTasks","planFile"]}}}}""",
			initialize["clientCapabilities"]!.ToJsonString());
	}

	[Fact]
	public async Task ShellTaskIsATrayItemWhoseBackgroundedToolNeverHoldsTheTurn() {
		await using var fixture = await AcpAgentSessionFixture.StartedAsync();
		var item = await StartTaskAsync(fixture, "task-held", "1");

		Assert.Equal((AgentBackgroundKind.Task, "shell", true), (item.Kind, item.Type, item.CanStop));
		Assert.Equal("tool:" + item.Id["task:".Length..], item.TranscriptItemId);
		Assert.Equal(SessionStatus.Waiting, fixture.Events.Status.Status);
		Assert.DoesNotContain(fixture.Messages, message => message.ItemType == "backgroundTask");
		fixture.Submit("hello");
		await fixture.WaitForMessageAsync(message => message.Type == "item-completed" && message.Text == "echo: hello");
		Assert.True(fixture.Session.BackgroundWork.Single().Running);
		// A background command spends no model tokens, so it never leaves an unreported share.
		Assert.DoesNotContain(fixture.Usage.Attempts, attempt => attempt.Activity.StartsWith("Background", StringComparison.Ordinal));
	}

	[Fact]
	public async Task ATaskThatFinishesAfterItsPromptHoldsTheSessionUntilTheTurnAnsweringItEnds() {
		await using var fixture = await AcpAgentSessionFixture.StartedAsync();
		await FinishAfterPromptAsync(fixture);

		Assert.Equal(SessionStatus.Waiting, fixture.Events.Status.Status);
		Assert.True(LastBackgroundChange(fixture).Running);
		Signal(fixture, "start-notification-turn");

		await Wait.UntilAsync(() => !LastBackgroundChange(fixture).Running);
		Assert.Equal(SessionStatus.Idle, fixture.Events.Status.Status);
		Assert.Equal([true, false], fixture.Events.Values.OfType<AgentBackgroundChanged>().Select(change => change.Running));
	}

	[Fact]
	public async Task AnAgentThatNeverAnswersItsBackgroundWorkSettlesWhenTheWorkEnds() {
		await using var fixture = AcpAgentSessionFixture.CreateWithoutBackgroundReports();
		await fixture.StartAsync();
		await FinishAfterPromptAsync(fixture);

		await Wait.UntilAsync(() => !LastBackgroundChange(fixture).Running);
		Assert.Equal(SessionStatus.Idle, fixture.Events.Status.Status);
	}

	[Fact]
	public async Task APromptInTheGapIsTheTurnThatAnswersTheFinishedTask() {
		await using var fixture = await AcpAgentSessionFixture.StartedAsync();
		await FinishAfterPromptAsync(fixture);

		fixture.Submit("hello");

		await fixture.WaitForMessageAsync(message => message.Type == "item-completed" && message.Text == "echo: hello");
		await Wait.UntilAsync(() => fixture.Events.Status.Status == SessionStatus.Idle);
		Assert.Empty(fixture.Session.BackgroundWork);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task EndingTheConversationInTheGapOwesNoTurn(bool fresh) {
		await using var fixture = await AcpAgentSessionFixture.StartedAsync();
		await FinishAfterPromptAsync(fixture);

		if (fresh) fixture.Session.StartNewConversation();
		else fixture.Session.Restart();

		await Wait.UntilAsync(() => !LastBackgroundChange(fixture).Running);
	}

	[Fact]
	public async Task AFailureReportedInsideItsPromptOwesNoTurn() {
		await using var fixture = await AcpAgentSessionFixture.StartedAsync();
		await StartTaskAsync(fixture, "task-failed", "1");

		Assert.False(LastBackgroundChange(fixture).Running);
		Assert.Equal(SessionStatus.Idle, fixture.Events.Status.Status);
	}

	[Fact]
	public async Task AUserStopOwesNoTurn() {
		await using var fixture = await AcpAgentSessionFixture.StartedAsync();
		var item = await StartTaskAsync(fixture, "task-held", "1");

		Assert.True(await fixture.Session.StopBackgroundTaskAsync(item.Id));

		await Wait.UntilAsync(() => fixture.Session.BackgroundWork.Single().State == AgentBackgroundState.Stopped);
		await Wait.UntilAsync(() => fixture.Events.Status.Status == SessionStatus.Idle);
		Assert.False(LastBackgroundChange(fixture).Running);
	}

	[Fact]
	public async Task RunningWorkHoldsTheStatusWhileItsItemListIsUndelivered() {
		await using var fixture = await AcpAgentSessionFixture.StartedAsync();
		var delivery = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		fixture.Session.BackgroundWorkChanged += _ => delivery.Task.GetAwaiter().GetResult();
		try {
			await StartTaskAsync(fixture, "task-held", "1");

			Assert.Equal(SessionStatus.Waiting, fixture.Events.Status.Status);
		} finally {
			delivery.SetResult();
		}
	}

	[Fact]
	public async Task AnUnpromptedTurnIsTheSessionsOwnWorkNotOrphanableTask() {
		await using var fixture = await AcpAgentSessionFixture.StartedAsync();
		fixture.Submit("task-turn");
		await fixture.WaitForMessageAsync(message => message.Type == "turn-completed" && message.ConversationId is null && message.TurnId == "1");

		var turn = fixture.Session.BackgroundWork.Single();
		Assert.Equal((AgentBackgroundKind.Turn, true, false), (turn.Kind, turn.Running, turn.Orphanable));
	}

	[Fact]
	public async Task AnUnpromptedTurnThatEndsIsNoLongerListed() {
		await using var fixture = await AcpAgentSessionFixture.StartedAsync();
		fixture.Submit("task-turn");
		await Wait.UntilAsync(() => fixture.Session.BackgroundWork.Count == 1);

		Signal(fixture, "release-turn");

		await Wait.UntilAsync(() => fixture.Session.BackgroundWork.Count == 0);
		await fixture.Events.WaitForAsync(value => value is AgentBackgroundChanged { Running: false });
	}

	[Fact]
	public async Task AScheduledWakeupIsRunningWorkUntilItFires() {
		await using var fixture = await AcpAgentSessionFixture.StartedAsync();
		var wakeup = await StartTaskAsync(fixture, "task-wakeup", "1");

		Assert.Equal(("wake-up", "check CI", true, true, false), (wakeup.Type, wakeup.Detail, wakeup.Running, wakeup.Orphanable, wakeup.CanStop));
		Assert.Equal(SessionStatus.Waiting, fixture.Events.Status.Status);
		fixture.Submit("hello");
		await fixture.WaitForMessageAsync(message => message.Type == "item-completed" && message.Text == "echo: hello");
		Assert.True(fixture.Session.BackgroundWork.Single().Running);

		Signal(fixture, "fire-wakeup");

		await Wait.UntilAsync(() => fixture.Session.BackgroundWork.Single().State == AgentBackgroundState.Completed);
		await fixture.Events.WaitForAsync(value => value is AgentBackgroundChanged { Running: false });
		Assert.Equal(SessionStatus.Idle, fixture.Events.Status.Status);
	}

	[Fact]
	public async Task TheWakeupAFiredTurnSchedulesOutlivesThatTurnsLaterUpdates() {
		await using var fixture = await AcpAgentSessionFixture.StartedAsync();
		Signal(fixture, "rearm-wakeup");
		await StartTaskAsync(fixture, "task-wakeup", "1");

		Signal(fixture, "fire-wakeup");

		await Wait.UntilAsync(() => fixture.Session.BackgroundWork.Any(item => item.Detail == "check CI again"));
		await Wait.UntilAsync(() => fixture.Session.BackgroundWork.All(item => item.Kind != AgentBackgroundKind.Turn));
		var wakeup = fixture.Session.BackgroundWork.Single();
		Assert.Equal(("check CI again", true), (wakeup.Detail, wakeup.Running));
		Assert.Equal(SessionStatus.Waiting, fixture.Events.Status.Status);
	}

	[Fact]
	public async Task StoppingTheLoopEndsItsScheduledWakeup() {
		await using var fixture = await AcpAgentSessionFixture.StartedAsync();
		await StartTaskAsync(fixture, "task-wakeup", "1");

		fixture.Submit("task-wakeup-stop");

		await Wait.UntilAsync(() => fixture.Session.BackgroundWork.All(item => !item.Running));
		await fixture.Events.WaitForAsync(value => value is AgentTurnStopped);
		await Wait.UntilAsync(() => fixture.Events.Status.Status == SessionStatus.Idle);
	}

	[Fact]
	public async Task AFailedTaskCarriesItsErrorOutputFileAndLateAttributedToolCall() {
		await using var fixture = await AcpAgentSessionFixture.StartedAsync();
		var item = await StartTaskAsync(fixture, "task-failed", "1");

		string call = item.Id["task:".Length..];
		Assert.Equal(
			(AgentBackgroundState.Failed, "No agent named Astra", Path.Combine(fixture.FakeAcpStateDirectory, call + ".output"), "tool:" + call, null),
			(item.State, item.Summary, item.OutputPath, item.TranscriptItemId, item.LastActivity));
	}

	[Theory]
	[InlineData(false, AgentBackgroundState.Stopped)]
	[InlineData(true, AgentBackgroundState.Completed)]
	public async Task StopGoesOutOnTheRootAndALaterTerminalStateCorrectsIt(bool corrected, AgentBackgroundState final) {
		await using var fixture = await AcpAgentSessionFixture.StartedAsync();
		if (corrected) Signal(fixture, "correct-stop");
		var item = await StartTaskAsync(fixture, "task-held", "1");

		Assert.True(await fixture.Session.StopBackgroundTaskAsync(item.Id));

		var notice = await fixture.WaitForMessageAsync(message => message.Summary == "Task stopped by user");
		Assert.Equal("notice", notice.Type);
		await Wait.UntilAsync(() => fixture.Session.BackgroundWork.Single().State == final);
		Assert.False(fixture.Session.BackgroundWork.Single().CanStop);
		Assert.Equal("fake-session:" + item.Id["task:".Length..], Assert.Single(Stops(fixture)));
		var tool = await fixture.WaitForMessageAsync(message => message.ItemId == "tool:" + item.Id["task:".Length..] && message.Type == "item-completed");
		Assert.Equal("cancelled", tool.Status);
	}

	[Fact]
	public async Task ATaskStartedInsideASubagentStopsThroughTheRoot() {
		await using var fixture = await AcpAgentSessionFixture.StartedAsync();
		var item = await StartTaskAsync(fixture, "task-in-subagent", "1");

		Assert.True(await fixture.Session.StopBackgroundTaskAsync(item.Id));

		await Wait.UntilAsync(() => fixture.Session.BackgroundWork.Single(work => work.Id == item.Id).State == AgentBackgroundState.Stopped);
		Assert.Equal("fake-session:child-task", Assert.Single(Stops(fixture)));
	}

	[Fact]
	public async Task WorkflowJournalsACardFromSpawnToItsFinalState() {
		await using var fixture = await AcpAgentSessionFixture.StartedAsync();
		var item = await StartTaskAsync(fixture, "workflow-held", "1");

		var started = await fixture.WaitForMessageAsync(message => message.ItemType == "backgroundTask" && message.Type == "item-started");
		Assert.Equal((item.Id, "1", "code-review", "workflow"), (started.ItemId, started.TurnId, started.Summary, started.Category));
		await Wait.UntilAsync(() => fixture.Session.BackgroundWork.Single().Usage is { TotalTokens: 1200 });
		Assert.Equal("Review: correctness", fixture.Session.BackgroundWork.Single().LastActivity);
		Signal(fixture, "release-workflow");

		var completed = await fixture.WaitForMessageAsync(message => message.ItemType == "backgroundTask" && message.Type == "item-completed");
		Assert.Equal(("completed", item.Id), (completed.Status, completed.ItemId));
		Assert.Contains(fixture.Usage.Attempts, attempt => attempt is { Activity: "Background workflow", State: "settled" });
		Assert.NotNull(completed.CompletedAtMs);
		Assert.Contains(fixture.Sessions.ReadMessages("fake", fixture.Workspace), message => message.ItemType == "backgroundTask" && message.Type == "item-completed");
	}

	[Fact]
	public async Task RestartStopsRunningTasksAndSettlesTheirCards() {
		await using var fixture = await AcpAgentSessionFixture.StartedAsync();
		await StartTaskAsync(fixture, "workflow-held", "1");

		fixture.Session.Restart();

		var settled = await fixture.WaitForMessageAsync(message => message.ItemType == "backgroundTask" && message.Type == "item-completed");
		Assert.Equal("stopped", settled.Status);
	}

	[Theory]
	[InlineData("input-custom-answer", "choice", new[] { "my own" }, """{"choice":"my own"}""")]
	[InlineData("input-custom-answer-multiple", "question_0", new[] { "Alpha", "mine" }, """{"question_0":["Alpha"],"question_0_custom":"mine"}""")]
	public async Task CustomAnswerCompanionsBecomeTheirQuestionsOther(string prompt, string question, string[] answer, string content) {
		await using var fixture = await AcpAgentSessionFixture.StartedAsync();
		fixture.Submit(prompt);

		var request = await fixture.WaitForMessageAsync(message => message.Type == "input-requested");
		var asked = Assert.Single(request.Questions!);
		Assert.Equal((question, true), (asked.Id, asked.AllowsOther));
		fixture.Session.ResolveInput(request.RequestId!, "accept", new Dictionary<string, IReadOnlyList<string>> { [question] = answer });

		await fixture.WaitForMessageAsync(message => message.Text == "custom answer: " + content);
	}

	private static async Task<AgentBackgroundItem> StartTaskAsync(AcpAgentSessionFixture fixture, string prompt, string turnId) {
		fixture.Submit(prompt);
		await fixture.WaitForMessageAsync(message => message.Type == "turn-completed" && message.ConversationId is null && message.TurnId == turnId);
		return fixture.Session.BackgroundWork.Last(item => item.Kind == AgentBackgroundKind.Task);
	}

	// The released task completes after its prompt, while the agent has yet to start the turn that answers it.
	private static async Task FinishAfterPromptAsync(AcpAgentSessionFixture fixture) {
		await StartTaskAsync(fixture, "task-held", "1");
		Signal(fixture, "release-task");
		await Wait.UntilAsync(() => fixture.Session.BackgroundWork.Single().State == AgentBackgroundState.Completed);
	}

	private static AgentBackgroundChanged LastBackgroundChange(AcpAgentSessionFixture fixture) => fixture.Events.Values.OfType<AgentBackgroundChanged>().Last();

	private static string[] Stops(AcpAgentSessionFixture fixture) => File.ReadAllLines(Path.Combine(fixture.FakeAcpStateDirectory, "stops.log"));
}
