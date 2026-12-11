using System.Text.Json;
using Weavie.AcpDistribution;
using Weavie.AgentClientProtocol;
using Weavie.Core.Agents;
using Weavie.Core.Configuration;
using Weavie.Core.FileSystem;
using Weavie.Core.Sessions;
using Weavie.Hosting.Agents.Claude;

namespace Weavie.Hosting.Agents;

/// <summary>Builds the one authoritative provider catalog shared by every platform host.</summary>
public static class AgentProviderComposition {
	/// <summary>Creates the terminal Claude provider and every installed ACP provider.</summary>
	public static AgentProviderRegistry Create(
		SettingsStore settings,
		ClaudeSessionStore claudeSessions,
		IAcpAgentCatalog acpAgents,
		AcpSessionStore sessions,
		AgentControlDefaults defaults) {
		ArgumentNullException.ThrowIfNull(settings);
		ArgumentNullException.ThrowIfNull(claudeSessions);
		ArgumentNullException.ThrowIfNull(acpAgents);
		var providers = new AgentProviderRegistry();
		var claude = new ClaudeAgentProvider(settings, claudeSessions);
		ArgumentNullException.ThrowIfNull(sessions);
		ArgumentNullException.ThrowIfNull(defaults);
		void Rebuild() => providers.ReplaceAll([claude, .. BuildAcpProviders(acpAgents, sessions, defaults)]);
		Rebuild();
		acpAgents.Changed += Rebuild;
		return providers;
	}

	private static IReadOnlyList<IAgentProvider> BuildAcpProviders(
		IAcpAgentCatalog catalog,
		AcpSessionStore sessions,
		AgentControlDefaults defaults) {
		IReadOnlyList<AcpLaunchSpec> launches;
		IReadOnlyList<AcpBrokenAgent> broken;
		try {
			launches = catalog.LaunchSpecs;
			broken = catalog.BrokenAgents;
		} catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException
			or InvalidDataException) {
			return [new UnavailableProvider("acp-config", "ACP agents", ex.Message)];
		}
		if (launches.Any(launch => launch.Id == "claude") || broken.Any(agent => agent.Id == "claude")) {
			return [new UnavailableProvider(
				"acp-config",
				"ACP agents",
				"The ACP provider id 'claude' is reserved by the terminal provider.")];
		}
		var providers = new List<IAgentProvider>(launches.Count + broken.Count);
		foreach (var launch in launches) {
			providers.Add(new AcpAgentProvider(
				Definition(launch),
				() => Definition(catalog.LaunchSpecs.Single(candidate => candidate.Id == launch.Id)),
				sessions,
				defaults,
				Console.WriteLine));
		}
		providers.AddRange(broken.Select(agent => new UnavailableProvider(
			agent.Id,
			agent.Name,
			$"{agent.Name} can't start: {agent.Reason} Reinstall or remove it from Manage ACP Agents.")));
		return providers;
	}

	/// <summary>The ACP agent definition an installed launch recipe describes.</summary>
	internal static AcpAgentDefinition Definition(AcpLaunchSpec launch) => new() {
		Id = launch.Id,
		Name = launch.Name,
		Command = launch.Command,
		Arguments = launch.Arguments,
		Environment = launch.Environment,
	};

	private sealed class UnavailableProvider : IAgentProvider {
		public UnavailableProvider(string id, string name, string reason) {
			Info = new AgentProviderInfo {
				Id = id,
				Name = name,
				Capabilities = AgentProviderCapabilities.StructuredPane,
				Available = false,
				UnavailableReason = reason,
			};
		}

		public AgentProviderInfo Info { get; }

		public string? ConversationId(string workspace) => null;

		public void SetConversation(string workspace, string? conversationId) =>
			throw new InvalidOperationException(Info.UnavailableReason);

		public IReadOnlyList<AgentTranscriptEntry> ReadTranscript(string workspace) =>
			throw new InvalidOperationException(Info.UnavailableReason);

		public IAgentSession CreateSession(AgentSessionContext context) =>
			throw new InvalidOperationException(Info.UnavailableReason);
	}
}
