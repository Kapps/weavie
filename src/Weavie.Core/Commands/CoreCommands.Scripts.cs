namespace Weavie.Core.Commands;

// Armed scripts. See docs/specs/token-free-waiting/design.md.
public static partial class CoreCommands {
	/// <summary>Stops one of the session's armed scripts by id.</summary>
	public const string StopScript = "weavie.script.stop";

	/// <summary>Picks one of the session's scripts and opens its tab.</summary>
	public const string ShowScripts = "weavie.script.show";

	/// <summary>Picks an entry of the session's script library and opens its SCRIPT.md.</summary>
	public const string ShowScriptLibrary = "weavie.script.library";

	/// <summary>Opens one of the session's scripts in its tab, by id.</summary>
	public const string OpenScript = "weavie.script.open";

	private static void RegisterScripts(CommandRegistry registry) {
		registry.Register(new CommandDefinition {
			Id = StopScript,
			Title = "Stop Script",
			RunsIn = CommandLocation.Core,
			OnTimeout = OperationSeverity.ActionFailed,
			Category = "Agent",
			Description = "Stop one of the session's live scripts, by its 'id' from listScripts; a running run is killed. From the palette it asks which.",
			Aliases = ["stop script", "disarm script", "kill script"],
			When = "scriptsArmed",
			ArgsSchemaJson = "{\"id\":{\"type\":\"string\",\"description\":\"The script's id; required\"}}",
		});

		registry.Register(new CommandDefinition {
			Id = ShowScripts,
			Title = "Show Scripts",
			RunsIn = CommandLocation.Web,
			Category = "Agent",
			Description = "Pick one of the session's scripts, live or ended, and open its description, script text and runs in an editor tab.",
			Aliases = ["armed scripts", "script runs", "script output"],
			When = "scriptsListed",
		});

		registry.Register(new CommandDefinition {
			Id = ShowScriptLibrary,
			Title = "Show Script Library",
			RunsIn = CommandLocation.Web,
			Category = "Agent",
			Description = "Pick an entry of the session's script library, personal or repository, and open its SCRIPT.md. Shadowed and invalid entries are listed too.",
			Aliases = ["script library", "saved scripts", "library scripts"],
		});

		registry.Register(new CommandDefinition {
			Id = OpenScript,
			Title = "Open Script",
			RunsIn = CommandLocation.Web,
			Category = "Agent",
			Description = "Open a script by id. To inspect its saved source, give capture as armed or the ISO start time of a retained run.",
			ShowInPalette = false,
			ArgsSchemaJson = """{"id":{"type":"string","description":"The script's id; required"},"capture":{"type":"string","description":"Optional: armed or the ISO start time of a retained run"}}""",
		});
	}
}
