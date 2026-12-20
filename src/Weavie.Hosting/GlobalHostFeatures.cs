using System.Text.Json;
using Weavie.AcpDistribution;
using Weavie.Core.Configuration;
using Weavie.Core.Inference;
using Weavie.Core.Theming;
using Weavie.Hosting.Desktop;
using Weavie.Hosting.Messaging;

namespace Weavie.Hosting;

/// <summary>
/// The app-wide host features every page gets, with or without a workspace: themes, settings writes, the device
/// setting groups, the agent defaults, and ACP installs, plus the live pushes when those change. A workspace's <see cref="HostCore"/> and the
/// welcome screen each attach one to their own message bus; dispose to detach from the app-global stores.
/// </summary>
internal sealed class GlobalHostFeatures : IDisposable {
	private readonly HostMessageBus _host;
	private readonly HostServices _services;
	private readonly Action<string> _log;
	private readonly List<IDisposable> _handlers = [];
	private readonly CancellationTokenSource _lifetime = new();

	// The device setting groups: each is a page global before navigation, a field of the hello's device settings,
	// and a "settings" push when one of its keys changes.
	private readonly DeviceGroup[] _deviceGroups;
	private readonly DeviceGroup _themeGroup;
	private readonly DesktopUpdateFeature? _desktopUpdates;

	public GlobalHostFeatures(HostMessageBus host, HostServices services, Action<string> log, DesktopRestartWindow window) {
		ArgumentNullException.ThrowIfNull(host);
		ArgumentNullException.ThrowIfNull(services);
		ArgumentNullException.ThrowIfNull(log);
		_host = host;
		_services = services;
		_log = log;
		_desktopUpdates = services.DesktopUpdates is { } updates ? new DesktopUpdateFeature(host, updates, window) : null;
		var settings = services.Settings;
		_deviceGroups = [
			new("fonts", "__WEAVIE_FONTS__", FontSettings.Keys, () => FontSettings.BuildJson(settings)),
			_themeGroup = new("theme", "__WEAVIE_THEME__", ThemeSettings.Keys, () => ThemeJson.Build(settings, services.ThemeOverrides, log)),
			new("editorOptions", "__WEAVIE_EDITOR_OPTIONS__", EditorSettings.Keys, () => EditorSettings.BuildJson(settings)),
			new("notifications", "__WEAVIE_NOTIFICATIONS__", NotificationSettings.Keys, () => NotificationSettings.BuildJson(settings)),
			new("motion", "__WEAVIE_MOTION__", MotionSettings.Keys, () => MotionSettings.BuildJson(settings)),
			new("agentDisplay", "__WEAVIE_AGENT_DISPLAY__", AgentSettings.DisplayKeys, () => AgentSettings.BuildDisplayJson(settings)),
		];
		WireThemes();
		WireSettings();
		WireAgents();
		WireInferenceControls();
		_handlers.Add(_host.Feature("diagnostics").Handle("log", MessageActivity.Droppable("Recording a page log entry"), WireJson.Default.WebLogMessage, (message, _) => {
			_log($"[web:{message.Level}] {message.Message}");
			return Task.CompletedTask;
		}));
		_services.Settings.SettingChanged += OnSettingChanged;
		_services.ThemeOverrides.Changed += OnThemeOverridesChanged;
		_services.Keybindings.KeybindingsChanged += PushCommandCatalog;
		_services.AgentProviders.Changed += PushAgentDefaults;
	}

	/// <summary>The page globals every Weavie page reads: agent defaults, the device setting groups, commands, and keybindings.</summary>
	public string BootstrapScript() =>
		$"window.__WEAVIE_AGENT__ = {AgentDefaultsJson()};"
		+ (_desktopUpdates?.BootstrapScript() ?? "")
		+ string.Concat(_deviceGroups.Select(group => $"window.{group.Global} = {group.Build()};"))
		+ $"window.__WEAVIE_COMMANDS__ = {_services.Keybindings.BuildCommandsJson()};"
		+ $"window.__WEAVIE_KEYBINDINGS__ = {_services.Keybindings.BuildKeybindingsJson()};";

	/// <summary>Every device setting group by name, for the hello.</summary>
	public string DeviceSettingsJson() =>
		$"{{{string.Join(',', _deviceGroups.Select(group => $"\"{group.Name}\":{group.Build()}"))}}}";

	public string AgentDefaultsJson() => AgentSettings.BuildJson(
		_services.Settings,
		[.. _services.AgentProviders.Providers.Select(provider => provider.Info)]);

	/// <summary>Makes <paramref name="providerId"/> the default for new sessions when it names an installed provider.</summary>
	public void RememberDefaultProvider(string? providerId) {
		string? provider = providerId?.Trim();
		if (!string.IsNullOrEmpty(provider) && _services.AgentProviders.FindInfo(provider) is not null) {
			_services.Settings.Set(AgentSettings.DefaultProvider, JsonSerializer.SerializeToElement(provider, WireJson.Default.String));
		}
	}

	private void WireThemes() {
		var themes = _host.Feature("themes");
		_handlers.Add(themes.Handle(
			"list", MessageActivity.ActionFailed("Listing themes"), WireJson.Default.EmptyPayload, WireJson.Default.IReadOnlyListThemeChoice, (_, _) => Task.FromResult(ThemeCatalog.List())));
		_handlers.Add(themes.Handle("preview", MessageActivity.ActionFailed("Previewing a theme"), WireJson.Default.ThemeIdRequest, WireJson.Default.JsonElement, (message, _) =>
			Task.FromResult(Weavie.Core.Theming.ThemeJson.PreviewSlot(message.Id, _services.ThemeOverrides))));
		_handlers.Add(themes.Handle("select", MessageActivity.ActionFailed("Applying a theme"), WireJson.Default.ThemeIdRequest, WireJson.Default.CommandWireResult, (message, _) =>
			Task.FromResult(CommandWireResult.From(ThemeCommands.SelectTheme(
				JsonSerializer.Serialize(message, WireJson.Default.ThemeIdRequest),
				_services.Settings)))));
		_handlers.Add(themes.Handle("selectEditor", MessageActivity.ActionFailed("Applying an editor theme"), WireJson.Default.EditorThemeRequest, WireJson.Default.CommandWireResult, (message, _) =>
			Task.FromResult(CommandWireResult.From(ThemeCommands.SelectEditorTheme(message.Id, message.Polarity, _services.Settings)))));
		_handlers.Add(themes.HandleConcurrent("search", MessageActivity.Droppable("Searching for themes"), WireJson.Default.ThemeSearchRequest, WireJson.Default.JsonElement, async (message, ct) => {
			using var http = new HttpClient();
			return await new OpenVsxThemeInstaller(http, OpenVsxThemeInstaller.DefaultRegistry)
				.SearchAsync(message.Query, message.Offset, message.SortBy, ct).ConfigureAwait(false);
		}));
		_handlers.Add(themes.HandleConcurrent("install", MessageActivity.ActionFailed("Installing a theme"), WireJson.Default.ThemeExtensionRequest, WireJson.Default.CommandWireResult, async (message, ct) =>
			CommandWireResult.From(await ThemeCommands.InstallFromOpenVsxAsync(
				JsonSerializer.Serialize(message, WireJson.Default.ThemeExtensionRequest),
				_services.Settings,
				ct).ConfigureAwait(false))));
		_handlers.Add(themes.HandleConcurrent(
			"previewExtension", MessageActivity.Droppable("Previewing a theme extension"), WireJson.Default.ThemeExtensionRequest, WireJson.Default.IReadOnlyListThemePreview,
			async (message, ct) => {
				using var http = new HttpClient();
				return await new OpenVsxThemeInstaller(http, OpenVsxThemeInstaller.DefaultRegistry)
					.PreviewAsync(message.Namespace, message.Name, message.Version, _services.ThemeOverrides, ct)
					.ConfigureAwait(false);
			}));
	}

	private void WireSettings() {
		var settings = _host.Feature("settings");
		_handlers.Add(settings.Handle(
			"get", MessageActivity.ActionFailed("Reading a setting"), WireJson.Default.SettingRead, WireJson.Default.JsonElement, (message, _) => Task.FromResult(ParseJson(_services.Settings.BuildGetJson(message.Key)))));
		_handlers.Add(settings.HandleOwned("set", MessageActivity.ActionFailed("Saving a setting"), WireJson.Default.SettingWrite, (message, page, _) => {
			if (DesktopUpdateSettings.Includes(message.Key)) {
				DesktopUpdateFeature.RequireLocal(page);
			}
			var result = _services.Settings.Set(message.Key, message.Value);
			return result.ShadowedByEnv is { } variable
				? throw new InvalidOperationException(
					$"{message.Key} is overridden by the {variable} environment variable, so this change has no effect until it's unset.")
				: Task.CompletedTask;
		}));
	}

	private void WireInferenceControls() => _handlers.Add(_host.Feature("inferenceControls").HandleConcurrent(
		"get",
		MessageActivity.ActionFailed("Asking the agent for its suggestion options"),
		WireJson.Default.EmptyPayload,
		WireJson.Default.InferenceChoices,
		(_, ct) => InferenceControlAxes.AskAsync(_services.Settings, _services.AgentProviders, ct)));

	private void WireAgents() {
		var agentDefaults = _host.Feature("agentDefaults");
		_handlers.Add(agentDefaults.Handle(
			"get", MessageActivity.ActionFailed("Reading agent defaults"), WireJson.Default.EmptyPayload, WireJson.Default.JsonElement, (_, _) => Task.FromResult(ParseJson(AgentDefaultsJson()))));
		_handlers.Add(agentDefaults.Handle("setProvider", MessageActivity.ActionFailed("Changing the default agent"), WireJson.Default.AgentProviderRequest, WireJson.Default.JsonElement, (message, _) => {
			RememberDefaultProvider(message.ProviderId);
			return Task.FromResult(ParseJson(AgentDefaultsJson()));
		}));

		var acpRegistry = _host.Feature("acpRegistry");
		_handlers.Add(acpRegistry.Handle(
			"list", MessageActivity.ActionFailed("Loading the agent registry"), WireJson.Default.EmptyPayload, WireJson.Default.IReadOnlyListAcpRegistryAgent, (_, ct) => _services.AcpAgents.ListRegistryAsync(ct)));
		// An npm install or a first uvx start downloads the agent, which can outlast a request, so installs answer at
		// once and report through "installed" when the check finishes.
		_handlers.Add(acpRegistry.Handle("install", MessageActivity.ActionFailed("Installing an agent"), WireJson.Default.AcpInstallMessage, (message, ct) => {
			_ = InstallAsync(message);
			return Task.CompletedTask;
		}));
	}

	private async Task InstallAsync(AcpInstallMessage message) {
		string? error = null;
		try {
			await _services.AcpAgents.InstallAsync(
				message.Id,
				message.Distribution,
				(launch, ct) => Weavie.AgentClientProtocol.AcpAgentCheck.VerifyAsync(
					Agents.AgentProviderComposition.Definition(launch),
					ct),
				_lifetime.Token).ConfigureAwait(false);
		} catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) {
			return;
		} catch (Exception ex) {
			error = ex.Message;
			_log($"[acp] installing {message.Id} ({message.Distribution}) failed: {ex}");
		}

		if (!_lifetime.IsCancellationRequested) {
			_host.Feature("acpRegistry").Publish("installed", WireJson.Default.InstallResult, new InstallResult(message.Id, message.Operation, error));
		}
	}

	private void OnSettingChanged(SettingChange change) {
		if (AgentSettings.Keys.Contains(change.Key)) {
			PushAgentDefaults();
		}

		PushDeviceGroups(group => group.Keys.Contains(change.Key));
	}

	private void OnThemeOverridesChanged(string themeId) {
		if (ThemeSettings.IsSelectedThemeId(_services.Settings, themeId)) {
			PushDeviceGroups(group => group == _themeGroup);
		}
	}

	private void PushDeviceGroups(Func<DeviceGroup, bool> changed) {
		foreach (var group in _deviceGroups.Where(changed)) {
			_host.Feature("settings").PublishJson(group.Name, group.Build());
		}
	}

	/// <summary>Re-pushes the agent defaults, e.g. once a PATH import may have changed which agents resolve.</summary>
	public void PushAgentDefaults() => _host.Feature("settings").PublishJson("agent-defaults", AgentDefaultsJson());

	private void PushCommandCatalog() => _host.Feature("commands").PublishJson(
		"catalog",
		$"{{\"commands\":{_services.Keybindings.BuildCommandsJson()},"
		+ $"\"keybindings\":{_services.Keybindings.BuildKeybindingsJson()}}}");

	private static JsonElement ParseJson(string json) {
		using var document = JsonDocument.Parse(json);
		return document.RootElement.Clone();
	}

	/// <inheritdoc/>
	public void Dispose() {
		_lifetime.Cancel();
		_desktopUpdates?.Dispose();
		_services.Settings.SettingChanged -= OnSettingChanged;
		_services.ThemeOverrides.Changed -= OnThemeOverridesChanged;
		_services.Keybindings.KeybindingsChanged -= PushCommandCatalog;
		_services.AgentProviders.Changed -= PushAgentDefaults;
		foreach (var handler in _handlers) {
			handler.Dispose();
		}
	}

	private sealed record DeviceGroup(string Name, string Global, IReadOnlyCollection<string> Keys, Func<string> Build);
	internal sealed record InstallResult(string Id, string Operation, string? Error);
	internal sealed record WebLogMessage(string Level, string Message);
	internal sealed record SettingRead(string Key);
	internal sealed record SettingWrite(string Key, JsonElement Value);
	internal sealed record AgentProviderRequest(string ProviderId);
	internal sealed record ThemeIdRequest(string Id);
	internal sealed record EditorThemeRequest(string Id, string Polarity);
	internal sealed record ThemeSearchRequest(string Query, int Offset, string SortBy);
	internal sealed record ThemeExtensionRequest(string Namespace, string Name, string Version);
}
