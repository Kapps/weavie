namespace Weavie.Core.Configuration;

/// <summary>Registers the armed-script settings. See docs/specs/token-free-waiting/design.md.</summary>
public static class ScriptSettings {
	/// <summary>How many runs of each armed script keep their output.</summary>
	public const string KeptRuns = "scripts.keptRuns";

	/// <summary>Registers armed-script settings into <paramref name="registry"/>.</summary>
	public static void Register(SettingsRegistry registry) {
		ArgumentNullException.ThrowIfNull(registry);
		registry.Register(new SettingDefinition {
			Key = KeptRuns,
			Kind = SettingKind.Int,
			Owner = SettingOwner.Machine,
			Description = "How many recent runs to keep per armed script, including the last 64 KB of output and the captured entry-file version for each run.",
			Aliases = ["script runs kept", "armed script history", "script output history"],
			Apply = ApplyMode.Live,
			Default = 10L,
			Validate = value => value is long kept && kept >= 1
				? ValidationResult.Success
				: ValidationResult.Failure("must be an integer of at least 1"),
		});
	}
}
