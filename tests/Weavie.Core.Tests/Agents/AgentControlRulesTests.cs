using Weavie.Core.Agents;
using Xunit;

namespace Weavie.Core.Tests.Agents;

public sealed class AgentControlRulesTests {
	private static AgentControlAxis Axis(string id, string? category, string value, params string[] options) => new() {
		Id = id,
		Label = id,
		Category = category,
		Kind = "select",
		Value = value,
		ValueLabel = value,
		Options = [.. options.Select(option => new AgentControlOption { Id = option, Label = option })],
	};

	// What the real agents advertise: Claude's plan is a permission mode, Codex's a control of its own.
	private static readonly AgentControlAxis ClaudeMode = Axis("mode", "mode", "bypassPermissions", "default", "plan", "bypassPermissions");
	private static readonly AgentControlAxis CodexMode = Axis("mode", "mode", "agent", "read-only", "agent");
	private static readonly AgentControlAxis CodexPlan = Axis("collaboration_mode", "collaboration_mode", "default", "default", "plan");
	private static readonly AgentControlAxis Fast = Axis("fast-mode", "speed", "off", "off", "on");
	private static readonly AgentControlAxis Ultracode = Axis("ultracode", "model_config", "off", "on", "off");
	private static readonly AgentControlAxis Effort = Axis("effort", "thought_level", "high", "low", "high");

	[Fact]
	public void ThePlanControlIsTheModeLikeControlThatCanEnterAndLeavePlan() {
		Assert.True(AgentControlRules.IsPlanControl(ClaudeMode));
		Assert.True(AgentControlRules.IsPlanControl(CodexPlan));
		Assert.False(AgentControlRules.IsPlanControl(CodexMode));
		Assert.False(AgentControlRules.IsPlanControl(Axis("collaboration_mode", null, "plan", "plan")));
		Assert.False(AgentControlRules.IsPlanControl(Axis("effort", "thought_level", "plan", "plan", "high")));
		Assert.True(AgentControlRules.Planning(CodexPlan with { Value = "plan" }));
		Assert.False(AgentControlRules.Planning(CodexPlan));
	}

	[Fact]
	public void RolesOnlySetRecognisedModelControls() {
		AgentControlAxis[] axes = [Axis("model", "model", "a", "a", "b"), Effort, Fast, Ultracode, ClaudeMode, CodexMode, CodexPlan];

		Assert.Equal(["model", "effort", "fast-mode", "ultracode"], axes.Where(AgentControlRules.RoleSettable).Select(axis => axis.Id));
	}

	[Fact]
	public void AccessAndUnclassifiedControlsRequireReviewAndPlanModeStaysLocal() {
		var approval = Axis("custom", "approval", "ask", "never", "ask");
		var sandbox = Axis("sandbox", null, "read", "write", "read");
		var unknown = Axis("custom", "other", "yes", "yes", "no");
		var planOnly = Axis("collaboration_mode", null, "plan", "plan");
		AgentControlAxis[] axes = [approval, sandbox, unknown, planOnly, CodexPlan, ClaudeMode, Fast];
		Assert.True(AgentControlRules.Approval(approval));
		Assert.True(AgentControlRules.Sandbox(sandbox));
		Assert.Equal([Fast], axes.Where(AgentControlRules.RoleSettable));
		Assert.Equal([approval, sandbox, unknown, ClaudeMode], axes.Where(AgentControlRules.RequiresReview));
	}

	[Fact]
	public void FastModeIsTheSpeedSwitchOrTheOlderIdAndNeverAChoice() {
		Assert.True(AgentControlRules.IsFast(Fast));
		Assert.True(AgentControlRules.IsFast(Axis("fast", "model_config", "false", "true", "false")));
		Assert.False(AgentControlRules.IsFast(Ultracode));
		Assert.False(AgentControlRules.IsFast(Axis("speed", "speed", "slow", "slow", "normal", "fast")));
	}

	[Fact]
	public void ASwitchIsAControlWhoseTwoOptionsAreOffAndOn() {
		Assert.True(AgentControlRules.IsSwitch(Ultracode));
		Assert.False(AgentControlRules.IsSwitch(CodexPlan));
		Assert.False(AgentControlRules.IsSwitch(Effort));
		Assert.True(AgentControlRules.On(Fast, "on"));
		Assert.False(AgentControlRules.On(Fast, "off"));
	}
}
