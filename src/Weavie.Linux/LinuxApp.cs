using System.Runtime.ExceptionServices;
using Weavie.Core;
using Weavie.Core.Credentials;
using Weavie.Core.FileSystem;
using Weavie.Core.Workspaces;
using Weavie.Hosting;
using Weavie.Hosting.Desktop;
using Weavie.Hosting.Desktop.Updates;
using Weavie.Linux.Hosting;
using Weavie.Linux.Native;

namespace Weavie.Linux;

/// <summary>
/// The Linux app: a window per open workspace, or the home screen when there is none, and what those windows share. One
/// process per user, which later launches hand themselves to. GTK main thread only, except <see cref="TakeAsync"/>.
/// </summary>
internal sealed partial class LinuxApp : IWorkspaceApp<WorkspaceWindow> {
	/// <summary>Runs work on the GTK main thread.</summary>
	internal static readonly IUiDispatcher Ui = new DelegateUiDispatcher(GtkMain.Invoke);

	/// <summary>The built web app, shipped beside the executable.</summary>
	internal static readonly string WebRoot = Path.Combine(AppContext.BaseDirectory, "wwwroot");

	private readonly AppSchemeHandler _scheme = new(WebRoot);
	private readonly ApplicationHotkeys _hotkeys;
	private readonly WorkspaceOpener<WorkspaceWindow> _opener;
	private InstanceServer? _instance;

	// The window used last comes first.
	private readonly List<WebWindow> _windows = [];
	private readonly Dictionary<WebWindow, Task> _closing = [];
	private bool _quitting;
	private Exception? _failure;

	/// <summary>Builds what the windows share. <paramref name="instance"/> brings later launches here until the app is done.</summary>
	internal LinuxApp(InstanceServer instance) {
		_instance = instance;
		// An updated copy that replaces this process has to find the app unclaimed.
		Services = HostServices.CreateDefault(
			new FileCredentialStore(WeaviePaths.CredentialsDir),
			settings => DesktopUpdater.ForThisApp(settings, ReleaseInstance),
			runner: null);
		_opener = new WorkspaceOpener<WorkspaceWindow>(this, Services.Machines, Recents);
		_scheme.Register(WebKit.webkit_web_context_get_default());
		_hotkeys = new ApplicationHotkeys(
			Services.CommandRegistry,
			Services.Keybindings,
			new LinuxGlobalHotkeys(token => Foremost?.ApplyActivationToken(token)),
			() => Foremost?.ToggleVisibility(),
			Log);
	}

	/// <summary>The stores every window shares.</summary>
	internal HostServices Services { get; }

	/// <summary>Recent workspaces: what the last launch had open, and the Open Recent list.</summary>
	internal RecentWorkspaces Recents { get; } = new(new LocalFileSystem(), path: null);

	/// <summary>The desktop's notifications, one channel per workspace.</summary>
	internal LinuxNotificationService Notifications { get; } = new(Log);

	/// <inheritdoc/>
	public IEnumerable<WorkspaceWindow> Workspaces => _windows.OfType<WorkspaceWindow>();

	private WelcomeWindow? Home => _windows.OfType<WelcomeWindow>().FirstOrDefault();

	// What the shortcut and a launch with nothing to open act on. A hidden window comes first: nothing else brings it back.
	private WebWindow? Foremost => _windows.Find(window => window.Hidden) ?? _windows.FirstOrDefault();

	internal static void Log(string line) {
		Console.WriteLine(line);
		Console.Out.Flush();
	}

	/// <summary>Records that the user switched to <paramref name="window"/>.</summary>
	internal void MarkUsed(WebWindow window) {
		if (_windows.Remove(window)) {
			_windows.Insert(0, window);
		}
	}

	/// <summary>
	/// Closes a window and ends what it showed. Closing the last one shows the home screen when <paramref name="home"/>,
	/// and quits otherwise.
	/// </summary>
	internal void Close(WebWindow window, bool home) {
		if (!_windows.Contains(window)) {
			return;
		}

		if (_windows.Count == 1) {
			if (!home) {
				Quit();
				return;
			}

			ShowHome();
		}

		_ = EndAsync(window);
	}

	/// <summary>Closes every window, then ends the main loop once all of them have shut down.</summary>
	internal void Quit() {
		if (_quitting) {
			return;
		}

		_quitting = true;
		foreach (var window in _windows.ToArray()) {
			_ = EndAsync(window);
		}
	}

	/// <summary>Reports a workspace that could not start, and closes its window.</summary>
	internal void ReportLoadFailure(WorkspaceWindow window, Exception failure) {
		Log($"[weavie] opening {window.Workspace.Label} failed: {failure}");
		GtkMain.Invoke(() => {
			if (_windows.Contains(window)) {
				Close(window, home: true);
				Tell("error", $"Couldn't open {window.Workspace.Label}", failure.Message);
			}
		});
	}

	/// <summary>Disposes what the windows shared, lets another process be the app, and installs a wanted update. After the main loop.</summary>
	internal void Shutdown() {
		_hotkeys.Dispose();
		Notifications.Dispose();
		Services.Dispose();
		ReleaseInstance();
		if (_failure is not null) {
			ExceptionDispatchInfo.Throw(_failure);
		}

		Services.DesktopUpdates.InstallOnExit();
	}

	private void ReleaseInstance() {
		_instance?.DisposeAsync().AsTask().GetAwaiter().GetResult();
		_instance = null;
	}

	/// <inheritdoc/>
	public void RefreshHome() => Home?.Refresh();

	/// <inheritdoc/>
	public void CloseHome() {
		if (Home is { } home) {
			Close(home, home: false);
		}
	}

	private void ShowHome() => _windows.Insert(0, new WelcomeWindow(this));

	private async Task EndAsync(WebWindow window) {
		_windows.Remove(window);
		var closing = window.CloseAsync();
		_closing.Add(window, closing);
		Exception? failure = null;
		try {
			await closing.ConfigureAwait(false);
		} catch (Exception ex) {
			failure = ex;
			Log($"[weavie] closing {window.Title} failed: {ex}");
		}

		GtkMain.Invoke(() => {
			_closing.Remove(window);
			if (failure is not null && _quitting) {
				_failure = failure;
			} else if (failure is not null) {
				Tell("error", $"{window.Title} didn't close cleanly", failure.Message);
			}

			if (_quitting && _closing.Count == 0) {
				GtkMain.Quit();
			}
		});
	}

	/// <summary>In the workspace used last, or in a dialog on the home screen, whose page shows no notifications.</summary>
	public void Tell(string level, string message, string detail) {
		if (Workspaces.FirstOrDefault() is { } window) {
			window.Notify(level, $"{message}: {detail}");
			return;
		}

		if (_windows.Count == 0) {
			ShowHome();
		}

		_windows[0].ShowAlert(message, detail);
	}
}
