namespace Weavie.Scripts;

/// <summary>What a session's armed scripts run with.</summary>
public sealed record ScriptEnvironment {
	/// <summary>Where the scripts and pending wakes are saved.</summary>
	public required IArmedScriptStore Store { get; init; }

	/// <summary>Mints each run's credential.</summary>
	public required IScriptCredentials Credentials { get; init; }

	/// <summary>Runs each run's child.</summary>
	public required IScriptProcess Process { get; init; }

	/// <summary>The session archive of workspace entry-file versions.</summary>
	public required IScriptSourceArchive Sources { get; init; }

	/// <summary>The clock ticks and time limits are measured on.</summary>
	public required TimeProvider Time { get; init; }

	/// <summary>The script library the session arms entries from.</summary>
	public required ScriptLibrary Library { get; init; }

	/// <summary>Where each script armed from the library keeps its copy of the entry, one folder per script id.</summary>
	public required string CopiesFolder { get; init; }

	/// <summary>The session's worktree root, where each run starts.</summary>
	public required string WorkingDirectory { get; init; }

	/// <summary>How many of each script's most recent runs, and of the most recent ended scripts, to keep.</summary>
	public required Func<long> KeptRuns { get; init; }
}

/// <summary>The armed-script capability the registry offers: arm a script, list them, and read the library.</summary>
public interface IScriptRegistry {
	/// <summary>The script library the session arms entries from.</summary>
	ScriptLibrary Library { get; }

	/// <summary>Arms <paramref name="arming"/>, replacing a script of the same name; throws <see cref="ScriptException"/> when refused.</summary>
	Task<ArmedScript> ArmAsync(ScriptArming arming, CancellationToken ct);

	/// <summary>Arms library entry <paramref name="arming"/> names; throws <see cref="ScriptException"/> when refused.</summary>
	Task<ArmedScript> ArmFromLibraryAsync(LibraryScriptArming arming, CancellationToken ct);

	/// <summary>Every script, live or ended, in arming order.</summary>
	IReadOnlyList<ArmedScript> Snapshot();
}
