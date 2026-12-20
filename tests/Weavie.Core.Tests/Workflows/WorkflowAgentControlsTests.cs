using Weavie.Core.Agents;
using Weavie.Core.Workflows;
using Weavie.Workflows;
using Xunit;

namespace Weavie.Core.Tests.Workflows;

public sealed class WorkflowAgentControlsTests {
	private static readonly AgentProviderInfo Acp = new() {
		Id = "fake-acp",
		Name = "Fake ACP",
		Capabilities = AgentProviderCapabilities.StructuredPane,
		Available = true,
	};

	private static readonly IReadOnlyList<AgentControlAxis> Axes = [
		Axis("mode", "mode", "ask", "ask", "auto"),
		Axis("model", "model", "alpha", "alpha", "beta"),
		Axis("fast", null, "false", "true", "false"),
	];

	private static AgentControlAxis Axis(string id, string? category, string value, params string[] options) => new() {
		Id = id,
		Label = char.ToUpperInvariant(id[0]) + id[1..],
		Category = category,
		Kind = "select",
		Value = value,
		ValueLabel = char.ToUpperInvariant(value[0]) + value[1..],
		Options = [.. options.Select(o => new AgentControlOption { Id = o, Label = char.ToUpperInvariant(o[0]) + o[1..] })],
	};

	private static string? Refusal(WorkflowDefinition definition, IReadOnlyList<WorkflowAgent> roles, AgentProviderInfo provider, IReadOnlyList<AgentControlAxis>? axes) =>
		WorkflowAgentControls.Refusal(definition, roles, provider, axes, AgentConsultation.None);

	private static WorkflowAgent Agent(string? model, params (string Id, string Value)[] options) => new() {
		Name = "builder",
		Provider = "fake-acp",
		Model = model,
		Options = options.ToDictionary(o => o.Id, o => o.Value),
	};

	private static WorkflowDefinition Definition(WorkflowAgent agent) => new() {
		Id = "flow",
		Description = "d",
		Inputs = [],
		Agents = [agent],
		Summary = null,
		SourceText = "",
		Continuations = [],
		Stages = [
			new WorkflowStage {
				Id = "build", If = null, Foreach = null, Then = new WorkflowThen.Sequential(), Context = WorkflowContext.Continue, Reuse = null,
				Agent = "builder", Role = null, Stages = [], Continuation = null, Outputs = [],
				Run = new WorkflowWork { Prompt = WorkflowTemplate.Empty, Skill = null, Args = null },
			},
		],
	};

	[Theory]
	[InlineData("gamma", "fast:true", "Stage \"build\" asks for model \"gamma\"; the agent advertises alpha, beta.")]
	[InlineData(null, "mode:auto", "Stage \"build\" sets option \"mode\", which a workflow cannot change. Only recognised model options are allowed.")]
	[InlineData(null, "model:beta", "Stage \"build\" sets option \"model\", the model; name it as the agent's model instead.")]
	[InlineData("beta", "mode:auto", "Stage \"build\" sets option \"mode\", which a workflow cannot change. Only recognised model options are allowed.")]
	[InlineData("alpha", "effort:high", "Stage \"build\" sets option \"effort\", which the agent doesn't advertise; it advertises fast.")]
	[InlineData(null, "fast:maybe", "Stage \"build\" sets option \"fast\" to \"maybe\"; the agent advertises true, false for it.")]
	public void RunStartRefusesWhatTheCurrentAxesRuleOut(string? model, string option, string refusal) {
		string[] pair = option.Split(':');
		Assert.Equal(refusal, Refusal(Definition(Agent(model, (pair[0], pair[1]))), [], Acp, Axes));
	}

	[Theory]
	[InlineData("approval", null)]
	[InlineData("isolation", "sandbox")]
	[InlineData("custom", "other")]
	public void AWorkflowCannotSetAccessOrUnclassifiedControls(string id, string? category) {
		var agent = Agent("alpha", (id, "on"));
		var error = Assert.Throws<AgentControlException>(() => WorkflowAgentControls.CheckOptions("build", agent, [.. Axes, Axis(id, category, "off", "on", "off")]));
		Assert.Contains($"option \"{id}\", which a workflow cannot change", error.Message, StringComparison.Ordinal);
	}

	[Fact]
	public void OptionsOfAnotherModelWaitForTheStageToOpen() {
		var agent = Agent("beta", ("effort", "high"));
		Assert.Null(Refusal(Definition(agent), [], Acp, Axes));
		var error = Assert.Throws<AgentControlException>(() => WorkflowAgentControls.CheckOptions("build", agent, Axes));
		Assert.Contains("\"effort\", which the agent doesn't advertise", error.Message, StringComparison.Ordinal);
	}

	[Fact]
	public void UnreadyControlsLeaveOnlyTheProviderChecks() {
		var agent = Agent("gamma", ("mode", "auto"));
		Assert.Null(Refusal(Definition(agent), [], Acp, null));
		Assert.Equal(
			"Stage \"build\" runs on agent \"builder\" of provider fake-acp, but this session runs other; only a stage with context fresh can run on another provider.",
			Refusal(Definition(agent), [], Acp with { Id = "other" }, null));
		Assert.Contains(
			"but Fake ACP runs in a terminal",
			Refusal(Definition(agent), [], Acp with { Capabilities = AgentProviderCapabilities.Terminal }, null),
			StringComparison.Ordinal);
		Assert.Null(Refusal(Definition(agent) with { Stages = [] }, [], Acp with { Id = "other" }, null));
	}

	[Fact]
	public void ATerminalAgentRefusesAForkNestedInAStageWithStages() {
		var nested = Definition(Agent(null));
		var inner = nested.Stages[0] with { Id = "task", Agent = null, Context = WorkflowContext.Fork };
		nested = nested with { Stages = [nested.Stages[0] with { Id = "group", Agent = null, Run = null, Stages = [inner] }] };
		Assert.Equal("Stage \"task\" requires its own conversation; Fake ACP runs in a terminal.",
			Refusal(nested, [], Acp with { Capabilities = AgentProviderCapabilities.Terminal }, null));
		Assert.Null(Refusal(nested, [], Acp, null));
	}

	[Fact]
	public void AFreshStageRunsOnAnotherProviderThatCanBeConsultedAndOffersItsModel() {
		var agent = Agent("gamma");
		var fresh = Definition(agent);
		fresh = fresh with { Stages = [fresh.Stages[0] with { Context = WorkflowContext.Fresh }] };
		var other = Acp with { Id = "other" };
		Assert.Equal(
			"Stage \"build\" runs on agent \"builder\" of provider fake-acp: No agent provider 'fake-acp' is registered. Call listAgents for the exact provider id.",
			Refusal(fresh, [], other, Axes));

		var providers = new AgentProviderRegistry();
		providers.Register(new FakeConsultProvider("fake-acp"));
		using var models = new AgentModelCatalog(providers);
		models.Start();
		var agents = new AgentConsultation(providers, models);
		Assert.Null(WorkflowAgentControls.Refusal(fresh, [], other, Axes, agents));
		models.Observe("fake-acp", [FakeConsultProvider.Models("alpha", "beta")], AgentModelSource.Session);
		Assert.Equal("Stage \"build\" asks for model \"gamma\"; fake-acp advertises alpha, beta.", WorkflowAgentControls.Refusal(fresh, [], other, Axes, agents));
		Assert.Null(WorkflowAgentControls.Refusal(Definition(Agent("beta")) with { Stages = fresh.Stages }, [], other, Axes, agents));

		var skill = fresh.Stages[0] with { Run = fresh.Stages[0].Run! with { Skill = "review" } };
		Assert.Equal(
			"Stage \"build\" runs skill \"review\" on agent \"builder\" of provider fake-acp, where Weavie can't check that the agent offers it; give the stage a prompt.",
			WorkflowAgentControls.Refusal(Definition(Agent("beta")) with { Stages = [skill] }, [], other, Axes, agents));

		var reuse = fresh.Stages[0] with { Id = "recheck", Agent = null, Reuse = "build" };
		Assert.Null(WorkflowAgentControls.Refusal(Definition(Agent("beta")) with { Stages = [fresh.Stages[0], reuse] }, [], other, Axes, agents));
		var fork = fresh.Stages[0] with { Id = "inner", Agent = null, Context = WorkflowContext.Fork };
		var group = fresh.Stages[0] with { Run = null, Stages = [fork] };
		Assert.Equal(
			"Stage \"inner\" forks the conversation of stage \"build\", which runs on provider fake-acp; a conversation there can't be forked.",
			WorkflowAgentControls.Refusal(Definition(Agent("beta")) with { Stages = [group] }, [], other, Axes, agents));
	}

	private static WorkflowDefinition RoleDefinition() {
		var pinned = Definition(Agent(null));
		var stage = pinned.Stages[0];
		return pinned with { Agents = [], Stages = [stage with { Agent = null, Role = "builder" }] };
	}

	[Fact]
	public void ARoleFilledStageMeetsThePinnedAgentsRefusalsAndAnUnfilledOneIsLeftToTheResolver() {
		var definition = RoleDefinition();
		Assert.Equal(
			"Stage \"build\" asks for model \"gamma\"; the agent advertises alpha, beta.",
			Refusal(definition, [Agent("gamma")], Acp, Axes));
		Assert.Contains(
			"runs on role \"builder\" of provider fake-acp",
			Refusal(definition, [Agent("beta")], Acp with { Id = "other" }, null), StringComparison.Ordinal);
		Assert.Null(Refusal(definition, [], Acp, Axes));
		Assert.Equal(
			"Stage \"build\" runs on role \"builder\", but Fake ACP runs in a terminal, where a stage can't choose its model; run the workflow in a native agent session.",
			Refusal(definition, [], Acp with { Capabilities = AgentProviderCapabilities.Terminal }, null));
	}

	[Fact]
	public void TheModelComesFromTheModelCategory() {
		var agent = Agent("beta", ("fast", "true"));
		Assert.Equal(new AgentControlValue("model", "beta"), WorkflowAgentControls.Model("build", agent, Axes));
		Assert.Null(WorkflowAgentControls.Model("build", Agent(null), Axes));
		WorkflowAgentControls.CheckOptions("build", agent, Axes);
		Assert.Throws<AgentControlException>(() => WorkflowAgentControls.Model("build", agent, [Axes[2]]));
	}

	[Fact]
	public void ARunMayChangeAllButThePermissionAndPlanControlsAndTheLineNamesTheModelAndHeldAxes() {
		Assert.Equal(["model", "fast"], Axes.Where(WorkflowAgentControls.Changeable).Select(axis => axis.Id));
		var plan = Axes[0] with {
			Id = "collaboration_mode",
			Category = "collaboration_mode",
			Options = [new AgentControlOption { Id = "default", Label = "Default" }, new AgentControlOption { Id = "plan", Label = "Plan" }],
		};
		Assert.False(WorkflowAgentControls.Changeable(plan));
		Assert.Equal("Workflow: build runs on Alpha, Fast False", WorkflowAgentControls.Line("build runs", Axes, ["model", "fast"]));
		Assert.Equal("Workflow: flow ended, back on Alpha", WorkflowAgentControls.Line("flow ended, back", Axes, []));
	}
}
