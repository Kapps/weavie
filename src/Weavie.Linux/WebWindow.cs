using System.Runtime.InteropServices;
using Weavie.Core.Shell;
using Weavie.Core.Workspaces;
using Weavie.Hosting;
using Weavie.Hosting.Web;
using Weavie.Linux.Hosting;
using Weavie.Linux.Native;

namespace Weavie.Linux;

/// <summary>
/// One of the app's windows: a GTK window filled by a web view, which is what a workspace and the home screen have in
/// common. GTK main thread only, except the <see cref="IWebSurface"/> page loads.
/// </summary>
internal abstract partial class WebWindow : IWebSurface, IShellWindow {
	private readonly IntPtr _window;
	private IntPtr _webView;
	private FolderPicker? _picker;
	private bool _closing;

	/// <summary>Creates the window without showing it; <see cref="Show"/> does once its size is known.</summary>
	protected WebWindow(LinuxApp app, string title) {
		App = app;
		Title = title;
		_window = Gtk.gtk_window_new();
		Gtk.gtk_window_set_title(_window, title);
		// A dialog blocks input to its own window's group, so each window is one: the others stay usable.
		IntPtr group = Gtk.gtk_window_group_new();
		Gtk.gtk_window_group_add_window(group, _window);
		GLib.g_object_unref(group);

		CloseRequestCallback onCloseRequest = (_, _) => {
			// Posted, so GTK's handler and a page message that asked for the close both return first.
			GtkMain.Invoke(() => App.Close(this, home: false));
			return 1;
		};
		_ = GLib.Connect(_window, "close-request", onCloseRequest, Marshal.GetFunctionPointerForDelegate(onCloseRequest));
		PropertyNotifyCallback onStateChanged = (_, _, _) => OnStateChanged();
		_ = GLib.Connect(_window, "notify::is-active", onStateChanged, Marshal.GetFunctionPointerForDelegate(onStateChanged));
		_ = GLib.Connect(_window, "notify::maximized", onStateChanged, Marshal.GetFunctionPointerForDelegate(onStateChanged));
		AttachChrome();
		AttachKeyController();
	}

	/// <summary>The app this window belongs to.</summary>
	protected LinuxApp App { get; }

	/// <summary>The message bridge to this window's page.</summary>
	protected HostBridge Bridge { get; } = new();

	/// <summary>The window's title, as the desktop lists it.</summary>
	internal string Title { get; }

	/// <summary>Whether the window was hidden by <see cref="ToggleVisibility"/>, which only showing it again undoes.</summary>
	internal bool Hidden => !Gtk.gtk_widget_get_visible(_window);

	/// <summary>Presents the window, then builds its web view: the desktop identifies the window before WebKit starts.</summary>
	protected void Show(int width, int height, bool maximized, string? activationToken) {
		Gtk.gtk_window_set_default_size(_window, width, height);
		if (maximized) {
			Gtk.gtk_window_maximize(_window);
		}

		Activate(activationToken);
		_webView = WebKit.NewWebView();
		Bridge.Attach(_webView);
		IntPtr settings = WebKit.webkit_web_view_get_settings(_webView);
		WebKit.webkit_settings_set_enable_developer_extras(settings, true);
		WebKit.EnableNativeRefreshRate(settings);
		Gtk.gtk_window_set_child(_window, _webView);
		if (!Gtk.gtk_widget_grab_focus(_webView)) {
			throw new InvalidOperationException("The Linux web view could not take keyboard focus.");
		}
	}

	/// <summary>Shows and raises the window, handing the compositor <paramref name="activationToken"/> when one came with the request.</summary>
	internal void Activate(string? activationToken) {
		ApplyActivationToken(activationToken);
		Gtk.gtk_window_present(_window);
	}

	/// <summary>Gives the window the token that lets the compositor raise it; an active window needs none.</summary>
	internal void ApplyActivationToken(string? token) {
		if (!string.IsNullOrEmpty(token) && !Gtk.gtk_window_is_active(_window)) {
			Gtk.gtk_window_set_startup_id(_window, token);
		}
	}

	/// <summary>Hides the window when it is active, else shows it — the <c>weavie.window.toggle</c> action.</summary>
	internal void ToggleVisibility() {
		if (Gtk.gtk_window_is_active(_window)) {
			Gtk.gtk_widget_set_visible(_window, false);
		} else {
			Activate(null);
		}
	}

	/// <summary>Shows the desktop's Open Folder picker over this window and opens the choice.</summary>
	internal void PickFolder() =>
		_picker ??= new FolderPicker(_window, chosen => {
			_picker = null;
			if (chosen is not null) {
				App.Open(new Workspace.Local(chosen));
			}
		});

	/// <summary>Shows a message in a native dialog over the window.</summary>
	internal void ShowAlert(string message, string detail) => Alert.Show(_window, message, detail);

	/// <summary>
	/// Takes the window off the screen and shuts down what it showed; completes when that is done. Call once, through
	/// <see cref="LinuxApp.Close"/>.
	/// </summary>
	internal async Task CloseAsync() {
		_closing = true;
		_picker?.Cancel();
		Bridge.Security.Revoke();
		DetachChrome();
		var ended = EndAsync();
		Gtk.gtk_widget_set_visible(_window, false);
		try {
			await ended.ConfigureAwait(false);
		} finally {
			// The web view outlives everything that still posts to it.
			GtkMain.Invoke(() => {
				Bridge.Detach();
				Gtk.gtk_window_destroy(_window);
			});
		}
	}

	/// <summary>Ends what the window showed. Starts while the window still has its size and state.</summary>
	protected abstract Task EndAsync();

	/// <summary>The window was maximized, restored, activated or deactivated.</summary>
	protected abstract void PushState(bool maximized, bool active);

	/// <summary>Pushes the window's current state to its page.</summary>
	protected void PushState() => PushState(Gtk.gtk_window_is_maximized(_window), Gtk.gtk_window_is_active(_window));

	/// <summary>The size to open the window at next time, which a maximized or hidden window keeps too.</summary>
	protected (int Width, int Height, bool Maximized) Measure() {
		Gtk.gtk_window_get_default_size(_window, out int width, out int height);
		return (width, height, Gtk.gtk_window_is_maximized(_window));
	}

	private void OnStateChanged() {
		if (_closing) {
			return;
		}

		if (Gtk.gtk_window_is_active(_window)) {
			App.MarkUsed(this);
		}
		PushState();
	}

	void IWebSurface.SetPageZoom(double factor) => WebKit.webkit_web_view_set_zoom_level(_webView, factor);

	Task IWebSurface.LoadAsync(string url, string startupScript) =>
		Bridge.Security.LoadAsync(url, startupScript,
			"this.webkit.messageHandlers.weavie.postMessage.bind(this.webkit.messageHandlers.weavie)",
			script => LinuxApp.Ui.InvokeAsync(() => {
				OnPage(() => InjectAtDocumentStart(script));
				return Task.CompletedTask;
			}, CancellationToken.None),
			target => GtkMain.Invoke(() => OnPage(() => WebKit.webkit_web_view_load_uri(_webView, target))));

	void IWebSurface.RenderHtml(string html) {
		Bridge.Security.Revoke();
		GtkMain.Invoke(() => OnPage(() => WebKit.webkit_web_view_load_html(_webView, html, IntPtr.Zero)));
	}

	// A page load is posted, so it can arrive once the web view is on its way out.
	private void OnPage(Action action) {
		if (!_closing) {
			action();
		}
	}

	private void InjectAtDocumentStart(string source) {
		IntPtr contentManager = WebKit.webkit_web_view_get_user_content_manager(_webView);
		WebKit.webkit_user_content_manager_remove_all_scripts(contentManager);
		IntPtr script = WebKit.webkit_user_script_new(
			source, WebKit.InjectTopFrame, WebKit.InjectAtDocumentStart, IntPtr.Zero, IntPtr.Zero);
		WebKit.webkit_user_content_manager_add_script(contentManager, script);
		WebKit.webkit_user_script_unref(script);
	}
}
