using System.Reflection;

namespace Weavie.Core.Configuration;

/// <summary>How the desktop app on this device updates itself. See docs/specs/desktop-updates.md.</summary>
public static class UpdateSettings {
	/// <summary>When updates are found, downloaded and installed.</summary>
	public const string Mode = "updates.mode";

	/// <summary>Which releases this device follows.</summary>
	public const string Channel = "updates.channel";

	/// <summary>Whether an update may be newer than the servers this device is connected to.</summary>
	public const string IgnoreServerVersions = "updates.ignoreServerVersions";

	/// <summary><see cref="Mode"/>: download quietly, install when the user says so.</summary>
	public const string Ask = "ask";

	/// <summary><see cref="Mode"/>: download quietly, install whenever Weavie quits.</summary>
	public const string Always = "always";

	/// <summary><see cref="Mode"/>: no request leaves the device until the user asks for one.</summary>
	public const string Off = "off";

	/// <summary><see cref="Channel"/>: promoted releases.</summary>
	public const string Stable = "stable";

	/// <summary><see cref="Channel"/>: the rolling build of main.</summary>
	public const string Latest = "latest";

	private static readonly string PackageChannel = typeof(UpdateSettings).Assembly
		.GetCustomAttributes<AssemblyMetadataAttribute>().Single(data => data.Key == "ReleaseChannel").Value!;

	/// <summary>Registers the update settings into <paramref name="registry"/>.</summary>
	public static void Register(SettingsRegistry registry) {
		ArgumentNullException.ThrowIfNull(registry);
		registry.Register(new SettingDefinition {
			Key = Mode,
			Kind = SettingKind.String,
			Owner = SettingOwner.Device,
			Description = "How the Weavie desktop app on this device updates. 'ask' downloads updates quietly and installs "
				+ "one when told to; 'always' also installs them automatically when you restart Weavie; 'off' makes no update request until asked. "
				+ "Runners update separately.",
			Aliases = ["auto update", "automatic updates", "desktop updates", "update mode"],
			AllowedValues = [Ask, Always, Off],
			Apply = ApplyMode.Live,
			Default = Ask,
		});
		registry.Register(new SettingDefinition {
			Key = Channel,
			Kind = SettingKind.String,
			Owner = SettingOwner.Device,
			Description = "Which releases the Weavie desktop app follows: 'stable' or 'latest' (every build of main). "
				+ "Defaults to the channel this copy was downloaded from. Switching never installs an older build.",
			Aliases = ["update channel", "release channel", "beta channel", "nightly"],
			AllowedValues = [Stable, Latest],
			Apply = ApplyMode.Live,
			Default = PackageChannel,
		});
		registry.Register(new SettingDefinition {
			Key = IgnoreServerVersions,
			Kind = SettingKind.Bool,
			Owner = SettingOwner.Device,
			Description = "Let a stable desktop update be newer than every connected server with loaded sessions. Off by "
				+ "default, because a desktop and server on different builds can lose features.",
			Aliases = ["ignore server version", "update past server"],
			Apply = ApplyMode.Live,
			Default = false,
		});
	}
}
