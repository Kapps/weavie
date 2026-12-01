using Weavie.Core.Agents;
using Weavie.Core.Mcp;
using Xunit;

namespace Weavie.Core.Tests.Agents;

public sealed class AgentTurnSubmissionTests {
	[Fact]
	public void ATerminalTurnTheUserDidNotTypeSaysWhoSentIt() {
		var origin = new AgentTurnOrigin.Script(["ci"]);

		var parts = (AgentTurnSubmission.Prompt("[ci]\nfailed") with { Origin = origin }).TerminalParts();

		Assert.Equal([$"{EmbeddedAgentGuidance.TurnOrigin(origin)}\n\n[ci]\nfailed"], parts);
		Assert.Equal(["typed"], AgentTurnSubmission.Prompt("typed").TerminalParts());
	}
}
