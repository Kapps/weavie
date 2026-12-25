using CoreGraphics;
using Foundation;
using Weavie.Core.Configuration;
using Weavie.Core.Layout;
using Weavie.Core.Sessions;
using Weavie.Core.Shell;
using Weavie.Core.Workspaces;
using Weavie.Hosting;
using Weavie.Hosting.Desktop;
using Weavie.Hosting.Web;
using Weavie.Mac.Hosting;
using WebKit;

namespace Weavie.Mac;

/// <summary>
/// One workspace window: a native <see cref="NSWindow"/> + <see cref="WKWebView"/> over its own <see cref="HostCore"/>,
/// the macOS counterpart of the Windows <c>WorkspaceWindow</c>. The app delegate owns a set of these (one per open
/// folder) so a second folder opens a real window the user switches between with normal macOS window switching, not a
/// relaunch. App-global stores (settings, keybindings, recents, hotkeys, dialogs) are shared in from the controller.
/// </summary>
internal sealed partial class WorkspaceWindow : IWorkspaceWindow, IWebSurface, IShellMenuActions {
	private readonly AppDelegate _app;
	private readonly HostBridge _bridge = new();
	private readonly MacAppMenuChannel _applicationMenu;
	private readonly HostCore _core;
	private readonly WeavieWebView _webView;
	private readonly SystemNotificationChannel _notifications;
	private NSObject? _resizeObserver;
	private NSObject? _closeObserver;
	private NSObject? _keyObserver;
	private NSObject? _resignKeyObserver;
	private NSObject? _miniaturizeObserver;
	private NSObject? _deminiaturizeObserver;
	private Task? _disposal;

	/// <summary>Opens a window onto <paramref name="workspace"/>, restoring its saved geometry, and starts the web app.</summary>
	public WorkspaceWindow(AppDelegate app, Workspace workspace) {
		ArgumentNullException.ThrowIfNull(app);
		ArgumentNullException.ThrowIfNull(workspace);
		_app = app;
		_notifications = app.Notifications.CreateChannel();
		_applicationMenu = app.CreateApplicationMenu();

		string resourcePath = NSBundle.MainBundle.ResourcePath
			?? throw new InvalidOperationException("No bundle resource path.");
		string wwwroot = Path.Combine(resourcePath, "wwwroot");

		var config = new WKWebViewConfiguration();
		config.UserContentController.AddScriptMessageHandler(_bridge, "weavie");
		// Monaco keys its WebKit text measurement on this token; without it the cursor drifts off the typed text.
		config.ApplicationNameForUserAgent = "Safari/605.1.15";
#if DEBUG
		// Allow the Web Inspector for local debugging (Debug builds only).
		config.Preferences.SetValueForKey(NSNumber.FromBoolean(true), new NSString("developerExtrasEnabled"));
#endif
		// An attention sound plays with no click on the page first.
		config.MediaTypesRequiringUserActionForPlayback = WKAudiovisualMediaTypes.None;
		// Render at the display's full refresh (120Hz) instead of WKWebView's default 60fps pacing.
		WebKitFeatureFlags.DisablePrefer60Fps(config.Preferences);

		_core = new HostCore(
			this,
			app.Services,
			workspace,
			WorkspaceHttpServerOptions.Native(wwwroot),
			UnavailableWorkspaceWebSocketBridge.Instance);

		// Startup geometry via the shared placement policy: saved-if-valid-and-on-screen, else centered.
		var screens = NSScreen.Screens
			.Select(s => new PixelRect((int)s.VisibleFrame.X, (int)s.VisibleFrame.Y, (int)s.VisibleFrame.Width, (int)s.VisibleFrame.Height))
			.ToList();
		var placement = WindowPlacement.Resolve(_core.SavedWindow, screens, 1280, 840);
		var frame = new CGRect(placement.X, placement.Y, placement.Width, placement.Height);
		_webView = new WeavieWebView(frame, config) {
			Inspectable = app.Services.Settings.RequireBool(DeveloperSettings.WebInspector),
		};
		_bridge.Attach(_webView);
#if DEBUG
		// Intercept the dev-server error page's weavie-dev:// action links (Retry / Load stale bundle).
		_webView.NavigationDelegate = new DevLinkNavigationDelegate(_bridge.Security,
			onRetry: () => _ = RetryDevServerAsync(),
			onLoadBundle: () => _ = LoadBundleAsync());
#endif

		Window = new NSWindow(
			frame,
			NSWindowStyle.Titled | NSWindowStyle.Closable | NSWindowStyle.Resizable | NSWindowStyle.Miniaturizable,
			NSBackingStore.Buffered,
			false) {
			Title = $"{workspace.Label} — weavie",
			ContentView = _webView,
		};
		ApplyChrome();
		_core.AttachPageZoom(this);
		if (!placement.UseSaved) {
			Window.Center();
		} else if (placement.Maximized) {
			Window.Zoom(null);
		}

		// Persist geometry on resize-end and on close; SaveWindow no-ops when nothing changed. Closing also tears the
		// window's core down and drops it from the controller. Becoming key marks it the global-hotkey toggle target.
		_resizeObserver = NSNotificationCenter.DefaultCenter.AddObserver(NSWindow.DidEndLiveResizeNotification, _ => SaveWindowState(), Window);
		_closeObserver = NSNotificationCenter.DefaultCenter.AddObserver(NSWindow.WillCloseNotification, _ => _app.OnWindowClosed(this), Window);
		_keyObserver = NSNotificationCenter.DefaultCenter.AddObserver(NSWindow.DidBecomeKeyNotification, _ => {
			_app.MarkActive(this);
			PushWindowState();
		}, Window);
		_resignKeyObserver = NSNotificationCenter.DefaultCenter.AddObserver(NSWindow.DidResignKeyNotification, _ => PushWindowState(), Window);
		_miniaturizeObserver = NSNotificationCenter.DefaultCenter.AddObserver(NSWindow.DidMiniaturizeNotification, _ => PushWindowState(), Window);
		_deminiaturizeObserver = NSNotificationCenter.DefaultCenter.AddObserver(NSWindow.DidDeminiaturizeNotification, _ => PushWindowState(), Window);
		_core.Ready += PushWindowState;
		Window.MakeKeyAndOrderFront(null);

		// Fire-and-forget so the readiness poll doesn't block the open.
		_ = LoadWebAppAsync();
	}

	/// <summary>What this window was opened on.</summary>
	public Workspace Workspace => _core.Workspace;

	/// <summary>Whether opening <paramref name="workspace"/> should come to this window.</summary>
	public bool Shows(Workspace workspace) => _core.Shows(workspace);

	/// <summary>The native window, so the controller can focus/raise it.</summary>
	public NSWindow Window { get; }

	/// <summary>Shows a transient notification in this window's page (e.g. a recent folder that is gone).</summary>
	public void Notify(string level, string message) => _core.Notify(level, message);

	/// <summary>Persists this window's geometry; no-op while miniaturized (a minimized frame isn't worth restoring).</summary>
	public void SaveWindowState() {
		if (Window.IsMiniaturized) {
			return;
		}

		_core.SaveWindow(CaptureWindowState());
	}

	/// <summary>
	/// Tears the window's core down (terminals / IDE-MCP / LSP) and removes its notification observers. Awaited, never
	/// blocked on: a disposal step can need the main thread this is called from.
	/// </summary>
	public Task DisposeCoreAsync() => _disposal ??= DisposeCoreOnceAsync();

	private async Task DisposeCoreOnceAsync() {
		if (_resizeObserver is not null) {
			NSNotificationCenter.DefaultCenter.RemoveObserver(_resizeObserver);
			_resizeObserver = null;
		}

		if (_closeObserver is not null) {
			NSNotificationCenter.DefaultCenter.RemoveObserver(_closeObserver);
			_closeObserver = null;
		}

		if (_keyObserver is not null) {
			NSNotificationCenter.DefaultCenter.RemoveObserver(_keyObserver);
			_keyObserver = null;
		}

		RemoveObserver(ref _resignKeyObserver);
		RemoveObserver(ref _miniaturizeObserver);
		RemoveObserver(ref _deminiaturizeObserver);
		DetachChrome();
		_core.Ready -= PushWindowState;
		_bridge.Security.Revoke();

		try {
			await _core.DisposeAsync();
		} finally {
			_notifications.Dispose();
			_applicationMenu.Dispose();
		}
#if DEBUG
		_devBringUp?.Dispose(); // kills the Vite dev server this window spawned; a reused one is left alone
#endif
	}

	internal void ActivateApplicationMenu() => _applicationMenu.Activate();

	private void PushWindowState() =>
		_core.PushWindowState(Window.IsZoomed, Window.IsKeyWindow && !Window.IsMiniaturized);

	private static void RemoveObserver(ref NSObject? observer) {
		if (observer is null) {
			return;
		}
		NSNotificationCenter.DefaultCenter.RemoveObserver(observer);
		observer = null;
	}

	/// <summary>Snapshots the current geometry, keeping the prior un-zoomed restore bounds while zoomed.</summary>
	private WindowState CaptureWindowState() {
		if (Window.IsZoomed && _core.SavedWindow is { } prior) {
			return prior with { Maximized = true };
		}

		var frame = Window.Frame;
		return new WindowState {
			X = (int)frame.X,
			Y = (int)frame.Y,
			Width = (int)frame.Width,
			Height = (int)frame.Height,
			Maximized = Window.IsZoomed,
		};
	}
}
