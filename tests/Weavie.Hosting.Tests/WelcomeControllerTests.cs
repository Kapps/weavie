using System.Text.Json;
using Weavie.Core.Configuration;
using Weavie.Core.Shell;
using Weavie.Hosting.Desktop;
using Weavie.Hosting.Messaging;
using Weavie.Hosting.Web;
using Xunit;

namespace Weavie.Hosting.Tests;

/// <summary>
/// The shared welcome flow drives the one welcome UI for every host: it injects the recents and app-wide page
/// globals, navigates to welcome.html, routes <c>window.menu</c> events to the host's open handlers, and serves the
/// app-wide features Getting Started needs with no workspace open. Pinned over the bridge contract, no web view.
/// </summary>
public sealed class WelcomeControllerTests : IDisposable {
	private readonly TempDirectory _temp = new("weavie-welcome");
	private readonly HostServices _services;
	private readonly FakeHostBridge _bridge = new();
	private readonly FakeWebSurface _surface = new();
	private readonly List<string> _recents = ["/a/one", "/b/two"];
	private readonly List<string> _opened = [];
	private readonly WelcomeWindow _window = new();
	private readonly WelcomeController _controller;
	private int _folderOpens;

	public WelcomeControllerTests() {
		LoginShellEnvironment.MarkImported();
		_services = TestHost.IsolatedServices(_temp.Path);
		_controller = new WelcomeController(
			new WelcomeHost(_bridge, _surface, new InlineUiDispatcher(), _window), _services, "app://app/welcome.html", () => _recents,
			() => _folderOpens++, _opened.Add);
	}

	[Fact]
	public async Task Show_InjectsWelcomeConfigAndPageGlobals_ThenNavigates() {
		await _controller.ShowAsync();

		Assert.StartsWith(
			"""window.__WEAVIE_WELCOME__ = {"recents":["/a/one","/b/two"],"setupCompleted":true,"chrome":{"menus":false,"caption":"press","resizeHandles":false,"barHeight":null,"controls":{"start":[],"end":["close"]},"inset":{"start":0,"end":0}}};""",
			_surface.LastScript,
			StringComparison.Ordinal);
		foreach (string global in new[] { "__WEAVIE_AGENT__", "__WEAVIE_THEME__", "__WEAVIE_COMMANDS__", "__WEAVIE_KEYBINDINGS__" }) {
			Assert.Contains($"window.{global} = ", _surface.LastScript, StringComparison.Ordinal);
		}

		Assert.Equal("app://app/welcome.html", _surface.LastNavigated);
	}

	[Fact]
	public async Task PackagedWelcomeServesDesktopStatusWithoutAWorkspaceHello() {
		var installed = new DesktopPackageIdentity("stable", "1.2.3", 104, "linux-x64", new string('a', 40));
		using var services = TestHost.IsolatedServices(_temp.CreateDirectory("desktop"), installed);
		var controller = new WelcomeController(
			new WelcomeHost(_bridge, _surface, new InlineUiDispatcher(), _window), services,
			"app://app/welcome.html", () => [], () => { }, _ => { });
		try {
			await controller.ShowAsync();
			Assert.Contains("window.__WEAVIE_DESKTOP_UPDATES__ = ", _surface.LastScript, StringComparison.Ordinal);
			_bridge.Receive(MessageEnvelope.Request(MessageScope.Host, null, "desktop", "desktopUpdates", "status",
				JsonSerializer.SerializeToElement(new { })).ToJson());
			var response = await Wait.ForReferenceAsync(() => _bridge.Sent
				.Select(message => MessageEnvelope.TryParse(message.Json, out var frame) ? frame : null)
				.FirstOrDefault(frame => frame is { Kind: MessageKind.Response, RequestId: "desktop" }));
			Assert.Equal(104, response.Payload.GetProperty("installedBuild").GetInt32());
		} finally {
			controller.Detach();
		}
	}

	[Fact]
	public async Task MenuMessages_RouteToTheOpenHandlers_IgnoringMalformedOnes() {
		await _controller.ShowAsync();

		_bridge.Receive("not json");
		_bridge.Receive(HostEvent("window", "menu", """{"action":"open-recent"}""")); // no path
		_bridge.Receive(HostEvent("window", "menu", """{"action":"open-folder"}"""));
		_bridge.Receive(HostEvent("window", "menu", """{"action":"open-recent","path":"/proj/x"}"""));

		await Wait.UntilAsync(() => _opened.Count == 1);
		Assert.Equal(["/proj/x"], _opened);
		Assert.Equal(1, _folderOpens);
	}

	[Fact]
	public async Task WindowMessages_ReachTheWelcomeWindow_AndChromeChangesArePushed() {
		await _controller.ShowAsync();

		_bridge.Receive(HostEvent("window", "control", """{"action":"close"}"""));
		_bridge.Receive(HostEvent("window", "captionPress", """{"button":0,"count":2}"""));
		await Wait.UntilAsync(() => _window.Calls.Count == 2);
		_window.Change(_window.Chrome with { Controls = new WindowControls([WindowControl.Close], []) });

		Assert.Equal(["close", "press:0:2"], _window.Calls);
		await Wait.UntilAsync(() => _bridge.PostedEvents("window", "chrome").Any(chrome =>
			chrome.GetProperty("controls").GetProperty("start").GetArrayLength() == 1));
	}

	[Fact]
	public async Task Detach_StopsServingThePage() {
		await _controller.ShowAsync();
		Assert.True(_bridge.HasMessageReceiver);

		_controller.Detach();

		Assert.False(_bridge.HasMessageReceiver);
	}

	[Fact]
	public async Task Refresh_ReinjectsLiveRecentsAndSetupState() {
		await _controller.ShowAsync();
		_recents.Clear(); // the host pruned the missing folder
		_services.Settings.Set(CoreSettings.GettingStartedCompleted, JsonSerializer.SerializeToElement(false));

		await _controller.RefreshAsync();

		Assert.StartsWith(
			"""window.__WEAVIE_WELCOME__ = {"recents":[],"setupCompleted":false,"chrome":{"menus":false,"caption":"press","resizeHandles":false,"barHeight":null,"controls":{"start":[],"end":["close"]},"inset":{"start":0,"end":0}}};""",
			_surface.LastScript,
			StringComparison.Ordinal);
	}

	[Fact]
	public async Task SettingsSet_WritesTheGlobalSettingAndPushesTheTheme() {
		await _controller.ShowAsync();

		var response = await RequestAsync("settings", "set", """{"key":"theme.mode","value":"light"}""");

		Assert.Null(response.Error);
		Assert.Equal("light", _services.Settings.RequireString(ThemeSettings.ModeKey));
		Assert.Equal("light", _bridge.LastEvent("settings", "theme")?.GetProperty("mode").GetString());
		var read = await RequestAsync("settings", "get", """{"key":"theme.mode"}""");
		Assert.Equal("light", read.Payload.GetProperty("value").GetString());
	}

	[Fact]
	public async Task SettingsSet_RejectsAnInvalidValue() {
		await _controller.ShowAsync();

		var response = await RequestAsync("settings", "set", """{"key":"theme.mode","value":"sepia"}""");

		Assert.NotNull(response.Error);
		Assert.Equal("system", _services.Settings.RequireString(ThemeSettings.ModeKey));
	}

	[Fact]
	public async Task AgentDefaults_WarnsClaudeIsMissing_WhenItsPathDoesNotResolve() {
		_services.Settings.Set(CoreSettings.ClaudePath, JsonSerializer.SerializeToElement(_temp.Combine("missing-claude")));
		await _controller.ShowAsync();

		var defaults = await RequestAsync("agentDefaults", "get", "{}");

		var claude = defaults.Payload.GetProperty("providers").EnumerateArray()
			.Single(provider => provider.GetProperty("id").GetString() == "claude");
		Assert.True(claude.GetProperty("available").GetBoolean());
		Assert.Contains("missing-claude", claude.GetProperty("warning").GetString(), StringComparison.Ordinal);
	}

	private async Task<MessageEnvelope> RequestAsync(string feature, string name, string payload) {
		string id = Guid.NewGuid().ToString("n");
		_bridge.Receive(
			$$"""{"scope":"host","session":null,"kind":"request","requestId":"{{id}}","feature":"{{feature}}","name":"{{name}}","payload":{{payload}},"error":null}""");
		return await Wait.ForReferenceAsync(() => _bridge.Sent
			.Select(sent => MessageEnvelope.TryParse(sent.Json, out var envelope) ? envelope : null)
			.FirstOrDefault(envelope => envelope is { Kind: MessageKind.Response } && envelope.RequestId == id));
	}

	private static string HostEvent(string feature, string name, string payload) =>
		$$"""{"scope":"host","session":null,"kind":"event","requestId":null,"feature":"{{feature}}","name":"{{name}}","payload":{{payload}},"error":null}""";

	public void Dispose() {
		_controller.Detach();
		_services.Dispose();
		_temp.Dispose();
	}

	private sealed class FakeWebSurface : IWebSurface {
		public string LastScript { get; private set; } = string.Empty;
		public string? LastNavigated { get; private set; }

		public void SetPageZoom(double factor) { }

		public void RenderHtml(string html) { }

		public Task LoadAsync(string url, string script) {
			LastNavigated = url;
			LastScript = script;
			return Task.CompletedTask;
		}
	}

	private sealed class WelcomeWindow : IShellWindow {
		public List<string> Calls { get; } = [];
		public WindowChrome Chrome { get; private set; } = new(
			false, CaptionMode.Press, false, null, new WindowControls([], [WindowControl.Close]), default);
		public event Action? ChromeChanged;

		public void Change(WindowChrome chrome) {
			Chrome = chrome;
			ChromeChanged?.Invoke();
		}

		public void Close() => Calls.Add("close");
		public void PressCaption(CaptionPress press) => Calls.Add($"press:{press.Button}:{press.Count}");
	}
}
