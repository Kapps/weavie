using Weavie.Core.Mcp;
using Weavie.Scripts;

namespace Weavie.Core.Scripts;

/// <summary>The script registry for servers without armed scripts.</summary>
public static class ScriptRegistry {
	/// <summary>A registry whose every call is a tool error.</summary>
	public static IScriptRegistry None { get; } = new Unavailable();

	private sealed class Unavailable : IScriptRegistry {
		public ScriptLibrary Library => throw Error();

		public Task<ArmedScript> ArmAsync(ScriptArming arming, CancellationToken ct) => throw Error();

		public Task<ArmedScript> ArmFromLibraryAsync(LibraryScriptArming arming, CancellationToken ct) => throw Error();

		public IReadOnlyList<ArmedScript> Snapshot() => throw Error();

		private static ToolUnavailableException Error() => new("Armed scripts are not available in this session.");
	}
}
