using Weavie.Core;
using Weavie.Core.Credentials;
using Weavie.Core.FileSystem;
using Weavie.Core.Workspaces;
using Weavie.Hosting;
using Weavie.Hosting.Desktop.Updates;

namespace Weavie.Win.Hosting;

/// <summary>
/// The Windows app layer (one per process): owns the app-global stores shared across every window and the open
/// workspaces, and as the <see cref="ApplicationContext"/> keeps the message loop alive across windows.
/// <para>
/// Lifecycle: launch reopens the last workspace (else the <c>workspace</c> setting, else the welcome window);
/// opening an already-open workspace focuses its window; closing the last workspace window via File ▸ Close Window
/// falls back to the welcome window, while the title-bar X quits; closing the welcome window quits.
/// </para>
/// </summary>
internal sealed class AppController : ApplicationContext {
	private readonly List<WorkspaceWindow> _windows = [];
	private readonly ApplicationHotkeys _hotkeys;
	private WorkspaceWindow? _lastActiveWindow;
	private WelcomeWindow? _welcome;
	private bool _exiting;

	public AppController() {
		// App-global Core stores shared by every window (and the welcome window); installs the console tee first.
		Services = HostServices.CreateDefault(new FileCredentialStore(WeaviePaths.CredentialsDir), settings => DesktopUpdater.ForThisApp(settings, ChildProcessJob.ReleaseSuccessor), runner: null);
		Notifications = new WindowsNotificationService();

		Recents.Log += line => {
			Console.WriteLine(line);
			Console.Out.Flush();
		};

		var initial = InitialWorkspace.Resolve(Services.Settings, Recents, Services.Machines);
		if (initial is null || OpenOrFocus(initial) is null) {
			ShowWelcome();
		}

		// Global hotkeys (e.g. ctrl+` → focus). Created last, after a window exists, so the WinForms
		// SynchronizationContext WindowsGlobalHotkeys captures is installed.
		_hotkeys = new ApplicationHotkeys(
			Services.CommandRegistry,
			Services.Keybindings,
			new WindowsGlobalHotkeys(),
			ToggleFrontmostWindow,
			line => {
				Console.WriteLine(line);
				Console.Out.Flush();
			});
	}

	/// <summary>The app-global Core stores, shared by every workspace window and the welcome window.</summary>
	public HostServices Services { get; }

	/// <summary>Recent workspaces: what the last launch had open, the Open Recent menu and the welcome window.</summary>
	public RecentWorkspaces Recents { get; } = new(new LocalFileSystem(), path: null);

	/// <summary>The process-wide Windows app-notification manager shared by every workspace channel.</summary>
	public WindowsNotificationService Notifications { get; }

	/// <summary>
	/// Shows <paramref name="workspace"/>: focuses the window that has it open, else opens a new one (dismissing the
	/// welcome window), and records it in recents. Returns the window, or <c>null</c> after saying why it can't be
	/// opened (its recents entry is pruned).
	/// </summary>
	public WorkspaceWindow? OpenOrFocus(Workspace workspace) {
		ArgumentNullException.ThrowIfNull(workspace);
		if (Services.Machines.Problem(workspace) is { } problem) {
			Recents.Remove(workspace);
			string message = $"Couldn't open {workspace.Label}: {problem}";
			if (_lastActiveWindow is { } active) {
				active.Notify("warn", message);
			} else {
				MessageBox.Show(_welcome, message, "Weavie", MessageBoxButtons.OK, MessageBoxIcon.Warning);
			}

			return null;
		}

		var existing = _windows.FirstOrDefault(window => window.Shows(workspace));
		if (existing is not null) {
			_lastActiveWindow = existing;
			Recents.Add(existing.Workspace);
			Activate(existing);
			return existing;
		}

		Recents.Add(workspace);
		var window = new WorkspaceWindow(this, workspace);
		_windows.Add(window);
		window.Activated += (_, _) => _lastActiveWindow = window;
		window.FormClosed += (_, _) => OnWorkspaceWindowClosed(window);
		_lastActiveWindow = window;
		window.Show();
		CloseWelcome();
		return window;
	}

	/// <summary>Closes the windows whose workspace <paramref name="window"/> shows too, now that it knows its repo's origin. UI thread.</summary>
	public void CloseReplaced(WorkspaceWindow window) {
		foreach (var other in _windows.Where(other => other != window && window.Shows(other.Workspace)).ToArray()) {
			other.Close();
		}
	}

	/// <summary>Shows the native folder picker (starting near the last workspace) and opens the chosen folder.</summary>
	public void OpenFolderInteractive(IWin32Window owner) {
		ArgumentNullException.ThrowIfNull(owner);
		using var dialog = new FolderBrowserDialog {
			Description = "Open Workspace Folder",
			UseDescriptionForTitle = true,
			ShowNewFolderButton = false,
		};
		if (Recents.LastOpened is Workspace.Local last && Directory.Exists(last.Folder)) {
			dialog.InitialDirectory = last.Folder;
		}

		if (dialog.ShowDialog(owner) == DialogResult.OK && !string.IsNullOrEmpty(dialog.SelectedPath)) {
			OpenOrFocus(new Workspace.Local(dialog.SelectedPath));
		}
	}

	/// <summary>Quits the app: closes the welcome window and every workspace window, then ends the message loop.</summary>
	public void Quit() {
		_exiting = true;
		var toClose = _windows.ToArray();
		CloseWelcome();
		if (toClose.Length == 0) {
			ExitThread();
			return;
		}

		foreach (var window in toClose) {
			window.Close(); // the last close handler calls ExitThread
		}
	}

	private static void Activate(Form window) {
		if (window.WindowState == FormWindowState.Minimized) {
			window.WindowState = FormWindowState.Normal;
		}

		window.Activate();
		window.BringToFront();
	}

	/// <summary>
	/// Toggles the most-recently-active workspace window (else the welcome window) for the global hotkey and
	/// <c>weavie.window.toggle</c>: focus it when behind, drop it behind when in front. No-op when nothing is open;
	/// marshals onto the target window's UI thread.
	/// </summary>
	private void ToggleFrontmostWindow() {
		Form? target = _lastActiveWindow is not null && _windows.Contains(_lastActiveWindow)
			? _lastActiveWindow
			: _windows.Count > 0 ? _windows[^1] : _welcome;
		if (target is null) {
			return;
		}

		if (target.InvokeRequired) {
			target.BeginInvoke(() => WindowFocus.Toggle(target));
		} else {
			WindowFocus.Toggle(target);
		}
	}

	private void OnWorkspaceWindowClosed(WorkspaceWindow window) {
		_windows.Remove(window);
		if (_lastActiveWindow == window) {
			_lastActiveWindow = _windows.Count > 0 ? _windows[^1] : null;
		}

		if (_exiting) {
			if (_windows.Count == 0) {
				ExitThread();
			}

			return;
		}

		if (_windows.Count > 0) {
			return;
		}

		// Last window closed: fall back to the welcome window only for File ▸ Close Window; the title-bar X / Alt+F4
		// quits instead.
		if (window.ClosedToWelcome) {
			ShowWelcome();
		} else {
			_exiting = true;
			ExitThread();
		}
	}

	private void ShowWelcome() {
		if (_welcome is not null) {
			Activate(_welcome);
			return;
		}

		_welcome = new WelcomeWindow(this);
		_welcome.FormClosed += (_, _) => OnWelcomeClosed();
		_welcome.Show();
	}

	private void CloseWelcome() => _welcome?.Close();

	private void OnWelcomeClosed() {
		_welcome = null;
		// Closing the welcome window with nothing else open quits the app.
		if (!_exiting && _windows.Count == 0) {
			_exiting = true;
			ExitThread();
		}
	}

	/// <inheritdoc/>
	protected override void Dispose(bool disposing) {
		if (disposing) {
			_hotkeys.Dispose(); // unregisters the OS hotkeys + tears down the message window
			Notifications.Dispose();
			Services.Dispose();
		}

		base.Dispose(disposing);
	}
}
