using System.Text.Json;
using Weavie.Core.Commands;

namespace Weavie.Core.Configuration;

/// <summary>The device's native WebView page zoom, expressed as a percentage of its normal layout.</summary>
public static class WindowZoom {
	/// <summary>Persisted percentage for native windows on this device.</summary>
	public const string Percent = "window.zoomPercent";
	private static readonly int[] Steps = [25, 33, 50, 67, 75, 80, 90, 100, 110, 125, 150, 175, 200, 250, 300, 400, 500];

	internal static void Register(SettingsRegistry registry) => registry.Register(new SettingDefinition {
		Key = Percent,
		Kind = SettingKind.Int,
		Owner = SettingOwner.Device,
		Apply = ApplyMode.Live,
		Description = "Page zoom percentage for all native Weavie windows on this device (25–500). Browser tabs use their browser’s page zoom.",
		Default = 100L,
		Validate = value => value is long percent && percent >= Steps[0] && percent <= Steps[^1]
			? ValidationResult.Success : ValidationResult.Failure("Choose a zoom percentage from 25 to 500."),
	});

	/// <summary>Steps a native window to the next zoom level or restores its normal size.</summary>
	public static void Adjust(SettingsStore settings, string command) {
		ArgumentNullException.ThrowIfNull(settings);
		long current = settings.RequireInt(Percent);

		long next = command switch {
			CoreCommands.ZoomIn => Steps.FirstOrDefault(step => step > current, Steps[^1]),
			CoreCommands.ZoomOut => Steps.LastOrDefault(step => step < current, Steps[0]),
			CoreCommands.ResetZoom => 100,
			_ => throw new ArgumentException("Unknown window zoom command.", nameof(command)),
		};
		if (current == next && command != CoreCommands.ResetZoom) {
			throw new InvalidOperationException($"Window zoom is already at {current}%.");
		}

		SetPercent(settings, next);
	}

	/// <summary>Remembers the layout zoom selected by a command or by a native WebView gesture.</summary>
	public static void SetPercent(SettingsStore settings, long percent) {
		ArgumentNullException.ThrowIfNull(settings);
		var resolved = settings.Resolve(Percent);
		if (resolved.Source == SettingSource.Environment) {
			throw new InvalidOperationException($"Window zoom is set by {settings.Registry.Require(Percent).EnvVar}.");
		}
		if (percent == 100) {
			settings.Clear(Percent);
		} else if (!Equals(resolved.Value, percent)) {
			settings.Set(Percent, JsonSerializer.SerializeToElement(percent, CoreJson.Default.Int64));
		}
	}
}
