using Weavie.Core.Json;

namespace Weavie.Core.Configuration;

/// <summary>Whether this device's Weavie animates: by the OS reduced-motion preference, or always or never.</summary>
public static class MotionSettings {
	/// <summary>The motion setting: <c>system</c>, <c>full</c> or <c>reduced</c>.</summary>
	public const string Motion = "interface.motion";

	/// <summary>The keys of the motion device group.</summary>
	public static readonly IReadOnlyList<string> Keys = [Motion];

	/// <summary>Registers the motion setting.</summary>
	public static void Register(SettingsRegistry registry) {
		ArgumentNullException.ThrowIfNull(registry);
		registry.Register(new SettingDefinition {
			Key = Motion,
			Kind = SettingKind.String,
			Owner = SettingOwner.Device,
			Description = "Animate Weavie as the OS reduced-motion preference says (system), always (full), or never (reduced).",
			Aliases = ["animations", "reduced motion", "reduce motion", "disable animations"],
			Apply = ApplyMode.Live,
			Default = "system",
			AllowedValues = ["system", "full", "reduced"],
		});
	}

	/// <summary>Builds the resolved motion device group for the web.</summary>
	public static string BuildJson(SettingsStore store) {
		ArgumentNullException.ThrowIfNull(store);
		return JsonWrite.Object(writer => writer.WriteString("motion", store.RequireString(Motion)));
	}
}
