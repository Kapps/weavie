using Weavie.Core.Agents;
using Weavie.Core.Mcp;
using Weavie.Scripts;

namespace Weavie.Core.Scripts;

/// <summary>Mints each run's credential as a script grant on the session's registry; its block calls change <paramref name="blocks"/>.</summary>
/// <param name="registry">The session's registry.</param>
/// <param name="blocks">The primary conversation's blocks.</param>
public sealed class RegistryScriptCredentials(CapabilityRegistryHost registry, IStructuredAgentBlocks blocks) : IScriptCredentials {
	/// <inheritdoc/>
	public IScriptCredential Mint(IRegistryCallLog log) {
		var grant = registry.CreateScriptGrant(new ScriptCaller(log, blocks));
		return new Credential(grant, new Dictionary<string, string>(StringComparer.Ordinal) {
			["WEAVIE_MCP_URL"] = registry.StreamableHttpUrl,
			["WEAVIE_MCP_TOKEN"] = grant.Credential.Token,
		});
	}

	private sealed class Credential(ScriptRegistryGrant grant, IReadOnlyDictionary<string, string> environment) : IScriptCredential {
		public IReadOnlyDictionary<string, string> Environment => environment;

		public ValueTask DisposeAsync() => grant.DisposeAsync();
	}
}
