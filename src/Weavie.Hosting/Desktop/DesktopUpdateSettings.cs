using Weavie.Core.Configuration;

namespace Weavie.Hosting.Desktop;

/// <summary>The device's preferred level of update automation.</summary>
internal enum DesktopUpdateMode {
	Ask,
	Always,
	Off,
}

/// <summary>The current device policy for desktop updates.</summary>
internal readonly record struct DesktopUpdatePreferences(DesktopUpdateMode Mode, DesktopUpdateChannel Channel, bool IgnoreServerVersions);

/// <summary>The device settings available to packaged desktop builds.</summary>
internal static class DesktopUpdateSettings {
	internal const string Mode = "updates.mode";
	internal const string Channel = "updates.channel";
	internal const string IgnoreServerVersions = "updates.ignoreServerVersions";

	internal static void Register(SettingsRegistry registry, DesktopPackageIdentity package) {
		registry.Register(new SettingDefinition {
			Key = Mode,
			Kind = SettingKind.String,
			Owner = SettingOwner.Device,
			Apply = ApplyMode.Live,
			Description = "Ask downloads updates and asks before installing. Always installs ready updates on quit. Off checks only when asked.",
			Default = nameof(DesktopUpdateMode.Ask),
			AllowedValues = Enum.GetNames<DesktopUpdateMode>(),
		});
		registry.Register(new SettingDefinition {
			Key = Channel,
			Kind = SettingKind.String,
			Owner = SettingOwner.Device,
			Apply = ApplyMode.Live,
			Description = "Choose Stable releases or rolling Latest builds for this desktop. Clear to follow the installed package's channel.",
			Default = package.Channel switch {
				"stable" => nameof(DesktopUpdateChannel.Stable),
				"latest" => nameof(DesktopUpdateChannel.Latest),
				_ => throw new InvalidDataException($"Unknown desktop package channel '{package.Channel}'."),
			},
			AllowedValues = Enum.GetNames<DesktopUpdateChannel>(),
		});
		registry.Register(new SettingDefinition {
			Key = IgnoreServerVersions,
			Kind = SettingKind.Bool,
			Owner = SettingOwner.Device,
			Apply = ApplyMode.Live,
			Description = "Let the desktop select Stable updates regardless of the builds of servers with loaded sessions.",
			Default = false,
		});
	}

	internal static bool Includes(string? key) => key is Mode or Channel or IgnoreServerVersions;

	internal static DesktopUpdatePreferences Read(SettingsStore store) => new(
		Enum.Parse<DesktopUpdateMode>(store.RequireString(Mode)),
		Enum.Parse<DesktopUpdateChannel>(store.RequireString(Channel)),
		store.RequireBool(IgnoreServerVersions));
}
