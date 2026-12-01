using Weavie.Core.Agents;

namespace Weavie.AgentClientProtocol;

public sealed partial class AcpAgentSession : IStructuredAgentBlocks {
	AgentBlock? IStructuredAgentBlocks.Find(string id) => Primary.Block(id);

	AgentPaneMessage? IStructuredAgentBlocks.Dashboard(string id) => Primary.Dashboard(id);

	bool IStructuredAgentBlocks.Apply(AgentBlockOperation operation) => Primary.ApplyDirect(operation);
}
