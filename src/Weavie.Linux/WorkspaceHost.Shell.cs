using Weavie.Core.Shell;
using Weavie.Hosting;
using Weavie.Linux.Hosting;
using Weavie.Linux.Native;

namespace Weavie.Linux;

// Native application/workspace actions for the web-rendered Linux File menu. Window-manager controls remain
// GTK-owned and are intentionally absent from this adapter.
internal sealed partial class WorkspaceHost {
	void IShellMenuActions.ShowOpenFolderPicker() {
		if (PickFolder() is { } chosen) {
			ReplaceWorkspace(chosen);
		}
	}

	void IShellMenuActions.OpenWorkspace(string path) {
		if (Directory.Exists(path)) {
			ReplaceWorkspace(path);
		} else {
			_recents!.Remove(path);
		}
	}

	void IShellMenuActions.CloseWindow() {
		if (_window == IntPtr.Zero) {
			return;
		}
		CloseWorkspace();
		WebKit.webkit_user_content_manager_remove_all_scripts(_contentManager);
		ShowWelcome();
	}

	void IShellMenuActions.Quit() => Quit();

	private void Quit() {
		if (_window == IntPtr.Zero) {
			return;
		}
		Gtk.gtk_window_close(_window);
		if (_window != IntPtr.Zero) {
			_services?.DesktopUpdates?.ApplicationQuit.Cancel();
		}
	}

	private void ReplaceWorkspace(string root) {
		DetachWelcome();
		CloseWorkspace();
		OpenWorkspace(root);
	}

	private void CloseWorkspace() => CloseWorkspaceAsync().GetAwaiter().GetResult();

	private async Task CloseWorkspaceAsync() {
		if (_core is null) {
			return;
		}

		SaveWindowState();
		var core = _core;
		var notificationChannel = _notificationChannel;
		_core = null;
		_notificationChannel = null;
		core.Ready -= PushWindowState;
		try {
			await core.DisposeAsync().ConfigureAwait(false);
		} finally {
			notificationChannel?.Dispose();
		}
	}
}
