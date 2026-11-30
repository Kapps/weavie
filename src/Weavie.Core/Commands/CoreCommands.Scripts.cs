namespace Weavie.Core.Commands;

// Armed scripts. See docs/specs/token-free-waiting/design.md.
public static partial class CoreCommands {
	/// <summary>Stops one of the session's armed scripts by id.</summary>
	public const string StopScript = "weavie.script.stop";

	private static void RegisterScripts(CommandRegistry registry) => registry.Register(new CommandDefinition {
		Id = StopScript,
		Title = "Stop Script",
		RunsIn = CommandLocation.Core,
		OnTimeout = OperationSeverity.ActionFailed,
		Category = "Agent",
		Description = "Stop one of the session's armed scripts, by its 'id' from listScripts; a running run is killed.",
		Aliases = ["stop script", "disarm script", "kill script"],
		When = "scriptsArmed",
		ArgsSchemaJson = "{\"id\":{\"type\":\"string\",\"description\":\"The script's id; required\"}}",
	});
}
