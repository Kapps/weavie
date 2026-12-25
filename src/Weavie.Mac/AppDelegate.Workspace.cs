using Weavie.Core.Workspaces;
using Weavie.Hosting.Desktop;

namespace Weavie.Mac;

// Workspace opening shared by the welcome screen and the web File menu: open a new window, or focus the one
// already showing that workspace.
internal sealed partial class AppDelegate : IWorkspaceApp<WorkspaceWindow> {
	/// <summary>Shows the Open Folder picker; the chosen folder opens in a new window via <see cref="OpenOrFocus"/>.</summary>
	internal void OpenFolderInteractive() {
		var panel = NSOpenPanel.OpenPanel;
		panel.Title = "Open Folder";
		panel.CanChooseFiles = false;
		panel.CanChooseDirectories = true;
		panel.AllowsMultipleSelection = false;
		panel.CanCreateDirectories = true;
		if (panel.RunModal() == 1 && panel.Url is { Path: { } chosen }) {
			OpenOrFocus(new Workspace.Local(chosen));
		}
	}

	/// <summary>Shows <paramref name="workspace"/>; its window, or null after telling the user why it can't be opened.</summary>
	internal WorkspaceWindow? OpenOrFocus(Workspace workspace) => _opener!.Open(workspace, Focus, () => {
		var window = new WorkspaceWindow(this, workspace);
		_windows.Add(window);
		_lastActive = window;
		return window;
	});

	// The macOS linker can't resolve an NSObject's explicit implementation of a generic interface, so these are public.
	public IEnumerable<WorkspaceWindow> Workspaces => _windows;

	public void RefreshHome() => _welcome?.RefreshRecents();

	public void Tell(string level, string message, string detail) {
		if (Frontmost is { } front) {
			front.Notify(level, $"{message}: {detail}");
			return;
		}

		using var alert = new NSAlert { AlertStyle = NSAlertStyle.Warning, MessageText = message, InformativeText = detail };
		alert.RunModal();
	}

	/// <summary>The empty state: a welcome window (welcome.html) shown at launch when no workspace resolves.</summary>
	private void ShowWelcome() {
		if (_welcome is not null) {
			_welcome.Window.MakeKeyAndOrderFront(null);
			return;
		}

		_welcome = new WelcomeWindow(this);
	}

	/// <summary>Records the welcome window as closed (so closing it with no workspace open lets the app terminate).</summary>
	internal void OnWelcomeClosed() => _welcome = null;

	// Dismisses the welcome window once a workspace opens; the workspace window already exists, so this isn't the
	// last window closing (the app keeps running).
	public void CloseHome() {
		_welcome?.Window.Close();
		_welcome = null;
	}

	private void Focus(WorkspaceWindow window) {
		_lastActive = window;
		NSApplication.SharedApplication.Activate();
		window.Window.MakeKeyAndOrderFront(null);
	}
}
