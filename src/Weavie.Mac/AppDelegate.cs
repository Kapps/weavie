using System.ComponentModel;
using Foundation;
using Weavie.Core;
using Weavie.Core.Credentials;
using Weavie.Core.FileSystem;
using Weavie.Core.Workspaces;
using Weavie.Hosting;
using Weavie.Hosting.Desktop;
using Weavie.Mac.Hosting;

namespace Weavie.Mac;

/// <summary>
/// The macOS application delegate: a thin controller over the open <see cref="WorkspaceWindow"/> set. It owns the
/// app-global pieces shared across windows (settings/keybindings via <see cref="HostServices"/>, recents, the native
/// dialogs, the UI-thread marshal, the PTY launcher, and the app-level global hotkeys) and exposes them to each
/// window. Opening a second folder opens a second native window, so normal macOS window switching moves between them.
/// </summary>
[Register("AppDelegate")]
public sealed partial class AppDelegate : NSApplicationDelegate {
	private readonly List<WorkspaceWindow> _windows = [];
	private readonly PosixPtyLauncher _ptyLauncher = new();
	private HostServices? _services;
	private RecentWorkspaces? _recents;
	private MacDialogs? _dialogs;
	private MacNotificationService? _notifications;
	private ApplicationHotkeys? _hotkeys;
	private MacAppMenu? _menu;
	private WorkspaceWindow? _lastActive;
	private WelcomeWindow? _welcome;
	private readonly List<Task> _coreDisposals = [];
	private Task? _quit;

	internal DesktopPackageIdentity? Package { get; init; }

	/// <summary>App-global Core stores (settings, keybindings, theme/remote/rail), shared by every window.</summary>
	internal HostServices Services => _services!;

	/// <summary>Recent workspaces, for File ▸ Open Recent and each window's shell config.</summary>
	internal RecentWorkspaces Recents => _recents!;

	/// <summary>Marshals work onto the main thread; shared by every window's bridge + web surface.</summary>
	internal IUiDispatcher Dispatcher { get => field!; private set; }

	/// <summary>The PTY backend launcher (stateless), shared by every window's sessions.</summary>
	internal IPtyLauncher PtyLauncher => _ptyLauncher;

	/// <summary>The native modal file dialogs, shared by every window.</summary>
	internal IHostDialogs Dialogs => _dialogs!;

	/// <summary>The process-wide UserNotifications center shared by every workspace channel.</summary>
	internal MacNotificationService Notifications => _notifications!;

	/// <summary>Installs the notification-center delegate before application launch finishes.</summary>
	public override void WillFinishLaunching(NSNotification notification) =>
		_notifications = new MacNotificationService();

	/// <summary>
	/// Builds the app-global stores + native pieces, opens the initial workspace window (or the welcome screen when
	/// none resolves), the menu, and the app-level global hotkeys, then activates the app.
	/// </summary>
	public override void DidFinishLaunching(NSNotification notification) {
		_services = HostServices.CreateDesktop(new FileCredentialStore(WeaviePaths.CredentialsDir), Package);
		// Surfaces in File ▸ Open Recent + the omnibar shell config, and drives reopen-last + the welcome screen.
		_recents = new RecentWorkspaces(new LocalFileSystem(), path: null);

		Dispatcher = new GuardedUiDispatcher(new DelegateUiDispatcher(action => {
			if (NSThread.IsMain) {
				action();
			} else {
				NSApplication.SharedApplication.BeginInvokeOnMainThread(action);
			}
		}), MacUiFailure.Report);
		_services.DesktopUpdates?.ApplicationQuit.AttachRestart(Dispatcher, () => {
			var app = NSApplication.SharedApplication;
			app.Terminate(app);
		});
		_dialogs = new MacDialogs();
		_menu = new MacAppMenu();
		NSApplication.SharedApplication.MainMenu = _menu.MainMenu;

		// Reopen the last workspace (else the explicit `workspace` setting); with neither, show the welcome screen
		// rather than silently opening the home directory.
		string? initial = InitialWorkspace.Resolve(_services.Settings, _recents);
		var firstWindow = initial is not null ? Open(initial) : null;
		if (firstWindow is null) {
			ShowWelcome();
		}

		// Global hotkeys (e.g. ctrl+` → toggle the front window): app-level, so a single registration covers every
		// window instead of each window's core re-registering the same chord. Dispatches to the front window.
		_hotkeys = new ApplicationHotkeys(
			_services.CommandRegistry,
			_services.Keybindings,
			new MacGlobalHotkeys(),
			() => Dispatcher.Post(ToggleFrontmost),
			Log);

		NSApplication.SharedApplication.Activate();

		// Unattended screenshot, gated on WEAVIE_SHOT_DIR so the shipped app never writes one.
		if (firstWindow is not null && ScreenshotRequest.FromEnvironment() is { } shot) {
			firstWindow.ScheduleSnapshot(shot);
		}
	}

	/// <summary>Quits the app when its last window is closed.</summary>
	public override bool ApplicationShouldTerminateAfterLastWindowClosed(NSApplication sender) => true;

	/// <summary>Defers quitting until every window's core, open or closing, has been disposed.</summary>
	public override NSApplicationTerminateReply ApplicationShouldTerminate(NSApplication sender) {
		if (_quit is not null) {
			return NSApplicationTerminateReply.Later;
		}

		_services?.DesktopUpdates?.ApplicationQuit.Begin();
		if (_welcome is not null) {
			_coreDisposals.Add(ReportFailure(_welcome.DisposeAsync()));
		}
		foreach (var window in _windows.ToArray()) {
			window.SaveWindowState();
			_coreDisposals.Add(ReportFailure(window.DisposeCoreAsync()));
		}

		_windows.Clear();
		var disposed = Task.WhenAll(_coreDisposals);
		if (disposed.IsCompleted) {
			return NSApplicationTerminateReply.Now;
		}

		_quit = ReplyWhenDisposedAsync(sender, disposed, () => sender.ReplyToApplicationShouldTerminate(true));
		return NSApplicationTerminateReply.Later;
	}

	internal static async Task ReplyWhenDisposedAsync(NSApplication sender, Task disposed, Action reply) {
		await disposed.ConfigureAwait(false);
		sender.BeginInvokeOnMainThread(reply);
	}

	/// <summary>Disposes the app-level hotkeys and shared stores on exit, after every window's core.</summary>
	public override void WillTerminate(NSNotification notification) {
		// AppKit ends the app without the runtime seeing an exit, so the ending is stamped here — otherwise a
		// quit is indistinguishable from being killed, which is the whole question when a window just vanishes.
		ExitJournal.Record("terminated by AppKit");
		_hotkeys?.Dispose(); // also disposes the global hotkey registrar
		_notifications?.Dispose();
		_services?.Dispose();
		if (_services?.DesktopUpdates is { } updates) {
			try {
				string executable = Environment.ProcessPath ?? throw new IOException("The Mac desktop executable could not be located.");
				updates.ApplicationQuit.InstallAfterCleanExitAsync(executable, Task.CompletedTask, DesktopInstallHandoff.Launch,
					CancellationToken.None).GetAwaiter().GetResult();
			} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or Win32Exception) {
				MacUiFailure.ShowUpdateError(DesktopInstallRecovery.ForQuitFailure(ex));
			}
		}
	}

	/// <summary>Records the key window and selects its native command-menu snapshot.</summary>
	internal void MarkActive(WorkspaceWindow window) {
		_lastActive = window;
		window.ActivateApplicationMenu();
	}

	/// <summary>
	/// Saves the closing window's geometry, drops it from the set, and disposes its core; closing the last workspace
	/// window with File ▸ Close Window returns to the welcome window (its close button quits).
	/// </summary>
	internal void OnWindowClosed(WorkspaceWindow window) {
		window.SaveWindowState();
		_windows.Remove(window);
		if (_windows.Count == 0 && _welcome is null && !window.ClosedToWelcome) {
			_services?.DesktopUpdates?.ApplicationQuit.Begin();
		}
		if (_lastActive == window) {
			_lastActive = _windows.LastOrDefault();
		}

		_coreDisposals.RemoveAll(disposal => disposal.IsCompleted);
		_coreDisposals.Add(ReportFailure(window.DisposeCoreAsync()));
		_lastActive?.ActivateApplicationMenu();
		if (_windows.Count == 0 && window.ClosedToWelcome) {
			ShowWelcome();
		}
	}

	/// <summary>
	/// Toggles <paramref name="target"/> for <c>weavie.window.toggle</c>: hide the app if active, else activate and
	/// raise the window. Must run on the main thread.
	/// </summary>
	internal void ToggleWindow(NSWindow target) {
		ArgumentNullException.ThrowIfNull(target);
		var app = NSApplication.SharedApplication;
		if (app.Active) {
			app.Hide(app);
		} else {
			app.Activate();
			target.MakeKeyAndOrderFront(null);
		}
	}

	/// <summary>Activates the app and raises one exact workspace window after a notification click.</summary>
	internal static void ActivateWindow(NSWindow target) {
		ArgumentNullException.ThrowIfNull(target);
		NSApplication.SharedApplication.Activate();
		target.MakeKeyAndOrderFront(null);
	}

	// The front window (last to become key, else the most-recently-opened) — the global toggle-hotkey target.
	private WorkspaceWindow? Frontmost =>
		_lastActive is not null && _windows.Contains(_lastActive) ? _lastActive : _windows.LastOrDefault();

	private void ToggleFrontmost() {
		if (Frontmost is { Window: var target }) {
			ToggleWindow(target);
		}
	}

	internal MacAppMenuChannel CreateApplicationMenu() =>
		(_menu ?? throw new InvalidOperationException("The macOS application menu is not initialized."))
			.CreateChannel();

	private async Task ReportFailure(Task disposal) {
		try {
			await disposal;
		} catch (Exception ex) {
			_services?.DesktopUpdates?.ApplicationQuit.RecordFailure();
			MacUiFailure.Report(ex);
		}
	}

	private static void Log(string line) {
		Console.WriteLine(line);
		Console.Out.Flush();
	}
}
