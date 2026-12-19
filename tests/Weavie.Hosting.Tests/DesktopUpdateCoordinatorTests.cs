using System.Text.Json;
using Weavie.Core.Configuration;
using Weavie.Core.Mcp;
using Weavie.Hosting.Desktop;
using Weavie.Hosting.Messaging;
using Weavie.Hosting.Web;
using Xunit;

namespace Weavie.Hosting.Tests;

public sealed class DesktopUpdateCoordinatorTests {
	private const string Commit = "0123456789abcdef0123456789abcdef01234567";
	private const string Platform = "linux-x64";

	[Theory]
	[InlineData("stable", "Stable")]
	[InlineData("latest", "Latest")]
	public void TheDeviceInheritsItsPackagedChannel(string channel, string expected) {
		using var temp = new TempDirectory("desktop-update-defaults");
		var (settings, updates) = HostServices.CreateProcessSettings(ReadPackage(temp, channel, 104), temp.Combine("settings.toml"), false);
		using (settings)
		using (updates) {
			var coordinator = Assert.IsType<DesktopUpdateCoordinator>(updates);
			Assert.Equal(104, coordinator.Installed.Build);
			Assert.Equal(new DesktopUpdatePreferences(DesktopUpdateMode.Ask, Enum.Parse<DesktopUpdateChannel>(expected), false), coordinator.Preferences);
			Assert.Collection(settings.Registry.Definitions.Where(definition => DesktopUpdateSettings.Includes(definition.Key)),
				AssertLiveDeviceSetting, AssertLiveDeviceSetting, AssertLiveDeviceSetting);
			Assert.Equal(SettingSource.Default, settings.Resolve(DesktopUpdateSettings.Channel).Source);
			Assert.False(File.Exists(settings.FilePath));
		}
	}

	[Fact]
	public void AnExplicitChoiceOfThePackagedChannelSurvivesAnInstallFromTheOtherChannel() {
		using var temp = new TempDirectory("desktop-update-channel");
		string file = temp.Combine("settings.toml");
		var (stable, stableUpdates) = HostServices.CreateProcessSettings(ReadPackage(temp, "stable", 104), file, false);
		using (stable)
		using (stableUpdates) {
			stable.Set(DesktopUpdateSettings.Channel, JsonSerializer.SerializeToElement("Stable"));
			Assert.Equal(SettingSource.UserFile, stable.Resolve(DesktopUpdateSettings.Channel).Source);
		}

		var (latest, latestUpdates) = HostServices.CreateProcessSettings(ReadPackage(temp, "latest", 108), file, false);
		using (latest)
		using (latestUpdates) {
			var coordinator = Assert.IsType<DesktopUpdateCoordinator>(latestUpdates);
			Assert.Equal(DesktopUpdateChannel.Stable, coordinator.Preferences.Channel);
			latest.Clear(DesktopUpdateSettings.Channel);
			Assert.Equal(DesktopUpdateChannel.Latest, coordinator.Preferences.Channel);
			Assert.Equal(SettingSource.Default, latest.Resolve(DesktopUpdateSettings.Channel).Source);
		}
	}

	[Fact]
	public async Task TwoWorkspaceWindowsReadAndWriteTheSameLiveDevicePolicy() {
		LoginShellEnvironment.MarkImported();
		using var temp = new TempDirectory("desktop-update-windows");
		using var services = TestHost.IsolatedServices(temp.Path, ReadPackage(temp, "stable", 104));
		var coordinator = Assert.IsType<DesktopUpdateCoordinator>(services.DesktopUpdates);
		List<DesktopUpdatePreferences> changes = [];
		coordinator.PreferencesChanged += () => changes.Add(coordinator.Preferences);
		var firstBridge = new FakeHostBridge();
		var secondBridge = new FakeHostBridge();
		await using var first = CreateWindow(services, firstBridge, temp.CreateDirectory("first"), HostTransport.Local);
		await using var second = CreateWindow(services, secondBridge, temp.CreateDirectory("second"), HostTransport.Local);
		await first.StartAsync();
		await second.StartAsync();

		await SetAsync(firstBridge, DesktopUpdateSettings.Mode, "Off");
		Assert.Equal("Off", (await GetAsync(secondBridge, DesktopUpdateSettings.Mode)).Payload.GetProperty("value").GetString());
		await SetAsync(secondBridge, DesktopUpdateSettings.Channel, "Latest");
		await SetAsync(secondBridge, DesktopUpdateSettings.IgnoreServerVersions, true);
		Assert.Equal("Latest", (await GetAsync(firstBridge, DesktopUpdateSettings.Channel)).Payload.GetProperty("value").GetString());
		Assert.True((await GetAsync(firstBridge, DesktopUpdateSettings.IgnoreServerVersions)).Payload.GetProperty("value").GetBoolean());
		Assert.Equal(new DesktopUpdatePreferences(DesktopUpdateMode.Off, DesktopUpdateChannel.Latest, true), coordinator.Preferences);
		Assert.Equal(3, changes.Count);

		await first.DisposeAsync();
		await SetAsync(secondBridge, DesktopUpdateSettings.Mode, "Always");
		Assert.Equal(DesktopUpdateMode.Always, coordinator.Preferences.Mode);
		Assert.Equal(4, changes.Count);
	}

	[Theory]
	[InlineData("set")]
	[InlineData("clear")]
	public async Task ARelayedRequestCannotChangeTheLocalDesktopChannel(string operation) {
		LoginShellEnvironment.MarkImported();
		using var temp = new TempDirectory("desktop-update-device-relay");
		using var services = TestHost.IsolatedServices(temp.Path, ReadPackage(temp, "stable", 104));
		var bridge = new FakeHostBridge();
		await using var core = CreateWindow(services, bridge, temp.CreateDirectory("workspace"), HostTransport.Local);
		await core.StartAsync();
		await SetAsync(bridge, DesktopUpdateSettings.Channel, "Latest");

		var response = await RequestAsync(bridge, "device", "settings", new { operation, key = DesktopUpdateSettings.Channel, value = "Stable" });

		Assert.True(response.Payload.GetProperty("isError").GetBoolean());
		Assert.Equal(DesktopUpdateChannel.Latest, services.DesktopUpdates!.Preferences.Channel);
		Assert.False(new SettingsTools(services.Settings, "desktop").OwnsMachineKey(DesktopUpdateSettings.Channel));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task BrowserAndWorkerHostsHaveNoDesktopUpdaterOrSettings(bool worker) {
		LoginShellEnvironment.MarkImported();
		using var temp = new TempDirectory("desktop-update-non-desktop");
		ReadPackage(temp, "latest", 104);
		using var services = TestHost.IsolatedServices(temp.Path);
		var bridge = new FakeHostBridge();
		await using var core = CreateWindow(services, bridge, temp.CreateDirectory("workspace"), worker ? HostTransport.Remote : HostTransport.Local);
		await core.StartAsync();

		Assert.Null(services.DesktopUpdates);
		Assert.DoesNotContain(services.Settings.Registry.Definitions, definition => DesktopUpdateSettings.Includes(definition.Key));
		var response = await GetAsync(bridge, DesktopUpdateSettings.Channel);
		Assert.Contains("Unknown setting", response.Error, StringComparison.OrdinalIgnoreCase);
	}

	[Fact]
	public void BuildZeroDoesNotCreateADesktopUpdaterEvenWithAReleaseStamp() {
		using var temp = new TempDirectory("desktop-update-development");
		ReadPackage(temp, "latest", 104);
		var package = DesktopPackageIdentity.Load(temp.Path, "1.2.3.0", Platform);
		var (settings, updates) = HostServices.CreateProcessSettings(package, temp.Combine("settings.toml"), false);
		using (settings) {
			Assert.Null(updates);
			Assert.DoesNotContain(settings.Registry.Definitions, definition => DesktopUpdateSettings.Includes(definition.Key));
		}
	}

	[Fact]
	public async Task WorkerReportsAreAdmittedFromTheLocalPageAndOwnedByItsWorkspaceWindow() {
		LoginShellEnvironment.MarkImported();
		using var temp = new TempDirectory("desktop-worker-reports");
		using var services = TestHost.IsolatedServices(temp.Path, ReadPackage(temp, "stable", 104));
		var observers = Assert.IsType<DesktopUpdateCoordinator>(services.DesktopUpdates).Workers;
		var bridge = new FakeHostBridge();
		await using var core = CreateWindow(services, bridge, temp.CreateDirectory("workspace"), HostTransport.Local);
		await core.StartAsync();

		var hello = await RequestAsync(bridge, "connection", "hello", new { });
		Assert.True(hello.Payload.GetProperty("home").GetProperty("desktopUpdates").GetBoolean());
		PublishWorkerReport(bridge, new WebPeer("foreign"), "opening", null);
		await core.DrainMessageIngressAsync(CancellationToken.None);
		Assert.False(observers.Current.AwaitingCatalogs);

		PublishWorkerReport(bridge, WebPeer.Native, "opening", null);
		await Wait.UntilAsync(() => observers.Current.AwaitingCatalogs);
		PublishWorkerReport(bridge, WebPeer.Native, "catalog", new DesktopWorkerCatalog("worker-one", "1.2.3.108", true));
		await Wait.UntilAsync(() => !observers.Current.AwaitingCatalogs);
		Assert.Equal(108, Assert.Single(observers.Current.Workers).Build);

		await core.DisposeAsync();
		Assert.Empty(observers.Current.Workers);
	}

	private static void PublishWorkerReport(FakeHostBridge bridge, WebPeer peer, string state, DesktopWorkerCatalog? catalog) {
		var report = new DesktopWorkerReport("remote:atlas", state, catalog);
		bridge.Receive(peer, MessageEnvelope.Event(MessageScope.Host, null, "desktopUpdates", "observeWorker",
			JsonSerializer.SerializeToElement(report, WireJson.Default.DesktopWorkerReport)).ToJson());
	}

	private static void AssertLiveDeviceSetting(SettingDefinition definition) {
		Assert.Equal(SettingOwner.Device, definition.Owner);
		Assert.Equal(ApplyMode.Live, definition.Apply);
	}

	private static DesktopPackageIdentity ReadPackage(TempDirectory temp, string channel, int build) {
		File.WriteAllText(temp.Combine(DesktopPackageIdentity.FileName), $$"""
			{"channel":"{{channel}}","version":"1.2.3","build":{{build}},"platform":"{{Platform}}","commit":"{{Commit}}"}
			""");
		return Assert.IsType<DesktopPackageIdentity>(DesktopPackageIdentity.Load(temp.Path, $"1.2.3.{build}", Platform));
	}

	private static HostCore CreateWindow(HostServices services, FakeHostBridge bridge, string workspace, HostTransport transport) => new(
		new TestPlatform(bridge) { Transport = transport }, services, workspace, WorkspaceHttpServerOptions.Native(workspace),
		UnavailableWorkspaceWebSocketBridge.Instance);

	private static Task<MessageEnvelope> GetAsync(FakeHostBridge bridge, string key) => RequestAsync(bridge, "settings", "get", new { key });

	private static async Task SetAsync(FakeHostBridge bridge, string key, object value) {
		var response = await RequestAsync(bridge, "settings", "set", new { key, value });
		Assert.Null(response.Error);
	}

	private static async Task<MessageEnvelope> RequestAsync(FakeHostBridge bridge, string feature, string name, object payload) {
		string id = Guid.NewGuid().ToString("n");
		bridge.Receive(MessageEnvelope.Request(MessageScope.Host, null, id, feature, name, JsonSerializer.SerializeToElement(payload)).ToJson());
		return await Wait.ForReferenceAsync(() => bridge.Sent
			.Select(sent => MessageEnvelope.TryParse(sent.Json, out var frame) ? frame : null)
			.FirstOrDefault(frame => frame is { Kind: MessageKind.Response } && frame.RequestId == id));
	}
}
