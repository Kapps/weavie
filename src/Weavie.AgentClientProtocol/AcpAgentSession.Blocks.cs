using Weavie.Core.Agents;

namespace Weavie.AgentClientProtocol;

public sealed partial class AcpAgentSession : IStructuredAgentBlocks, IStructuredAgentFindings {
	/// <inheritdoc/>
	public AgentBlock FindingRevision(string? conversationId, string blockId, string revision) =>
		_sessions.ReadFindingRevision(_definition.Id, _context.Workspace, conversationId, blockId, revision);

	AgentBlock? IStructuredAgentBlocks.Find(string id) => Primary.Block(id);

	AgentPaneMessage? IStructuredAgentBlocks.Dashboard(string id) => Primary.Dashboard(id);

	bool IStructuredAgentBlocks.Apply(AgentBlockOperation operation) => Primary.ApplyDirect(operation);
}
