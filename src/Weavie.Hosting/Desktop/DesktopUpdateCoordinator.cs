using Weavie.Core.Configuration;

namespace Weavie.Hosting.Desktop;

/// <summary>Owns desktop update policy for the lifetime of a packaged desktop process.</summary>
internal sealed class DesktopUpdateCoordinator : IDisposable {
	private readonly SettingsStore _settings;

	internal DesktopUpdateCoordinator(DesktopPackageIdentity installed, SettingsStore settings) {
		Installed = installed;
		_settings = settings;
		_settings.SettingChanged += OnSettingChanged;
	}

	internal DesktopPackageIdentity Installed { get; }
	internal DesktopUpdatePreferences Preferences => DesktopUpdateSettings.Read(_settings);
	internal DesktopWorkerObservations Workers { get; } = new();
	internal event Action? PreferencesChanged;

	private void OnSettingChanged(SettingChange change) {
		if (DesktopUpdateSettings.Includes(change.Key)) {
			PreferencesChanged?.Invoke();
		}
	}

	/// <inheritdoc />
	public void Dispose() => _settings.SettingChanged -= OnSettingChanged;
}
