using Weavie.Core.Agents;
using Weavie.Core.Configuration;
using Weavie.Core.Mcp;

namespace Weavie.Core.Scripts;

/// <summary>What a session's armed scripts run with.</summary>
public sealed record ScriptEnvironment {
	/// <summary>Where the scripts and pending wakes are saved.</summary>
	public required ArmedScriptStore Store { get; init; }

	/// <summary>The session's registry, which mints each run's credential.</summary>
	public required CapabilityRegistryHost Registry { get; init; }

	/// <summary>Runs each run's child.</summary>
	public required IScriptProcess Process { get; init; }

	/// <summary>The clock ticks and time limits are measured on.</summary>
	public required TimeProvider Time { get; init; }

	/// <summary>The session's worktree root, where each run starts.</summary>
	public required string WorkingDirectory { get; init; }

	/// <summary>The settings read for <see cref="ScriptSettings.KeptRuns"/>.</summary>
	public required SettingsStore Settings { get; init; }

	/// <summary>The primary conversation's blocks, which a run's block calls change at once.</summary>
	public required IStructuredAgentBlocks Blocks { get; init; }
}

/// <summary>The armed-script capability the registry offers: arm a script, and list them.</summary>
public interface IScriptRegistry {
	/// <summary>Arms <paramref name="arming"/>, replacing a script of the same name; throws <see cref="ScriptException"/> when refused.</summary>
	Task<ArmedScript> ArmAsync(ScriptArming arming, CancellationToken ct);

	/// <summary>Every script, live or ended, in arming order.</summary>
	IReadOnlyList<ArmedScript> Snapshot();
}

/// <summary>The script registry for servers without armed scripts.</summary>
public static class ScriptRegistry {
	/// <summary>A registry whose every call is a tool error.</summary>
	public static IScriptRegistry None { get; } = new Unavailable();

	private sealed class Unavailable : IScriptRegistry {
		public Task<ArmedScript> ArmAsync(ScriptArming arming, CancellationToken ct) => throw Error();

		public IReadOnlyList<ArmedScript> Snapshot() => throw Error();

		private static ToolUnavailableException Error() => new("Armed scripts are not available in this session.");
	}
}
