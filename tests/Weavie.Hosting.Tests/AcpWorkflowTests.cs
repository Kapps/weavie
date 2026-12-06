using System.Text.Json;
using Weavie.Core.Agents;
using Weavie.Core.Configuration;
using Weavie.Core.Workflows;
using Weavie.Workflows;
using Xunit;

namespace Weavie.Hosting.Tests;

/// <summary>An ACP agent carries the live stage on every turn and completes it through the session registry.</summary>
public sealed class AcpWorkflowTests {
	private const string Flow = """
		id: flow
		description: one stage the fake agent completes itself
		stages:
		  - id: build
		    run:
		      prompt: 'mcp:completeStage:{"outputs":{"pr":"https://example.test/pull/7"},"summary":"opened the PR"}'
		    outputs: { pr: pr }
		""";

	[Fact]
	public async Task StageTurnCarriesTheStageBlockAndCompletesThroughTheRegistry() {
		await using var fixture = AcpAgentSessionFixture.Create(allowAllPermissions: true, persistedSessionId: null);
		Directory.CreateDirectory(Path.Combine(fixture.Workspace, ".weavie", "workflows"));
		File.WriteAllText(Path.Combine(fixture.Workspace, ".weavie", "workflows", "flow.yaml"), Flow);
		await fixture.StartAsync();

		var run = fixture.Workflow.Start("flow", JsonDocument.Parse("{}").RootElement);
		Assert.True(fixture.WorkflowKickoffs.TryDequeue(out var kickoff));
		fixture.Submit(kickoff.Text);

		await fixture.WaitForMessageAsync(message =>
			message.Text?.StartsWith("completeStage: Complete. The workflow is finished; end your turn now.", StringComparison.Ordinal) == true);
		Assert.Equal(WorkflowPhase.Done, fixture.Workflow.Current!.Phase);
		Assert.Equal("https://example.test/pull/7", fixture.Workflow.Current.Frames[0].Outputs["build"]["pr"].Render());
		string log = Path.Combine(fixture.FakeAcpStateDirectory, "assistant-context.log");
		string context = File.ReadAllText(log);
		Assert.Contains($"Run {run.Id} of workflow \"flow\" is at stage \"build\"", context, StringComparison.Ordinal);

		// A finished run attaches nothing to later turns.
		fixture.Submit("after");
		await fixture.WaitForMessageAsync(message => message.Text == "echo: after");
		Assert.Equal(context, File.ReadAllText(log));
	}

	[Fact]
	public async Task SkillStageRunsTheProviderCommandWithItsImagesAndTheStageBlockAfterIt() {
		await using var fixture = AcpAgentSessionFixture.Create(allowAllPermissions: true, persistedSessionId: null);
		Directory.CreateDirectory(Path.Combine(fixture.Workspace, ".weavie", "workflows"));
		File.WriteAllText(Path.Combine(fixture.Workspace, ".weavie", "workflows", "skilled.yaml"), """
			id: skilled
			description: one skill stage
			stages:
			  - id: review
			    run: { skill: review, args: the diff }
			""");
		await fixture.StartAsync();

		var run = fixture.Workflow.Start("skilled", JsonDocument.Parse("{}").RootElement);
		Assert.True(fixture.WorkflowKickoffs.TryDequeue(out var kickoff));
		Assert.True(fixture.Workflow.TryClaimKickoff(kickoff));
		string image = Path.Combine(fixture.Workspace, "shot.png");
		File.WriteAllBytes(image, [1, 2, 3]);
		fixture.Deliver(kickoff, [new WorkflowTurnImage(image, "image/png")]);

		await fixture.WaitForMessageAsync(message => message.Text == "review command: the diff [1 image(s)]");
		string context = File.ReadAllText(Path.Combine(fixture.FakeAcpStateDirectory, "assistant-context.log"));
		Assert.Contains($"Run {run.Id} of workflow \"skilled\" is at stage \"review\"", context, StringComparison.Ordinal);
	}

	[Fact]
	public async Task AnAgentWithoutImageSupportRefusesAStageTurnWithImagesBeforeTakingIt() {
		await using var fixture = AcpAgentSessionFixture.CreateWithoutImagesAdapter();
		await fixture.StartAsync();
		string image = Path.Combine(fixture.Workspace, "shot.png");
		File.WriteAllBytes(image, [1, 2, 3]);

		var refusal = Assert.ThrowsAny<Exception>(() =>
			fixture.Deliver(WorkflowKickoff.Prompt("look at this"), [new WorkflowTurnImage(image, "image/png")]));

		Assert.Contains("does not accept image prompts", refusal.Message, StringComparison.Ordinal);
	}

	[Fact]
	public async Task AStageTurnIsRecordedAsTheWorkflowsAndStillCarriesTheReadersPreferences() {
		await using var fixture = await AcpAgentSessionFixture.StartedAsync();
		fixture.Settings.Set(AgentSettings.PreferVisuals, JsonSerializer.SerializeToElement(true));

		fixture.Deliver(WorkflowKickoff.Prompt("go") with { Run = "r-1", Visit = 3, Purpose = WorkflowKickoffPurpose.Revise }, []);

		await fixture.WaitForMessageAsync(message => message.Text == "echo: go");
		var blocks = AcpPromptAssertions.Blocks(Assert.Single(AcpPromptAssertions.Read(fixture))).ToArray();
		Assert.Equal(("go", $"\n\n{AgentPromptPreferences.Visuals} {AgentPromptPreferences.EveryPrompt}\n\n"),
			(blocks[0].GetProperty("text").GetString(), blocks[1].GetProperty("text").GetString()));
		Assert.Equal(new AgentTurnOrigin.Workflow("r-1", 3, "revise"),
			Assert.Single(fixture.Messages, message => message.Type == "user-message").Origin);
	}
}
