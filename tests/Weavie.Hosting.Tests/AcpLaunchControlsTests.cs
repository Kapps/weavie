using Weavie.AgentClientProtocol;
using Weavie.Core.Agents;
using Xunit;

namespace Weavie.Hosting.Tests;

public sealed class AcpLaunchControlsTests {
	private static AcpAgentDefinition Definition(string id, Dictionary<string, string> environment) => new() {
		Id = id,
		Name = id,
		Command = "agent",
		Arguments = [],
		Environment = environment,
	};

	private static AgentControlTargets Controls(string axis, string value) => new(new Dictionary<string, string> { [axis] = value }, null);

	private static readonly Dictionary<string, string> NoneHeld = [];

	[Fact]
	public void CodexKeepsTheRestOfItsDeclaredConfig() {
		var definition = Definition("codex-acp", new() { ["CODEX_CONFIG"] = """{"model":"old","sandbox_mode":"read-only"}""", ["OTHER"] = "kept" });

		var launch = AcpLaunchControls.Apply(definition, Controls("model", "gpt-new"), NoneHeld);

		Assert.Equal("""{"model":"gpt-new","sandbox_mode":"read-only"}""", launch.Environment["CODEX_CONFIG"]);
		Assert.Equal("kept", launch.Environment["OTHER"]);
	}

	[Fact]
	public void AnAgentThatTakesNoLaunchControlIsUntouched() {
		var definition = Definition("claude-acp", []);

		Assert.Same(definition, AcpLaunchControls.Apply(definition, Controls("model", "opus"), NoneHeld));
	}

	[Fact]
	public void AnEmptyDeclaredConfigIsUnset() {
		var launch = AcpLaunchControls.Apply(Definition("codex-acp", new() { ["CODEX_CONFIG"] = "" }), Controls("model", "gpt-new"), NoneHeld);

		Assert.Equal("""{"model":"gpt-new"}""", launch.Environment["CODEX_CONFIG"]);
	}

	[Theory]
	[InlineData("{not json")]
	[InlineData("[]")]
	public void ADeclaredConfigCodexWouldRejectIsLeftForItToReject(string declared) {
		var definition = Definition("codex-acp", new() { ["CODEX_CONFIG"] = declared });

		Assert.Same(definition, AcpLaunchControls.Apply(definition, Controls("model", "gpt-new"), NoneHeld));
	}

	[Fact]
	public void CodexWithNoModelToRestoreIsUntouched() {
		var definition = Definition("codex-acp", []);

		Assert.Same(definition, AcpLaunchControls.Apply(definition, Controls("mode", "plan"), NoneHeld));
	}
}
