using Weavie.Core.Workspaces;

namespace Weavie.Mac;

// Workspace opening shared by the welcome screen and the web File menu: open a new window, or focus the one
// already showing that workspace.
public sealed partial class AppDelegate {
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

	/// <summary>
	/// Shows <paramref name="workspace"/>: focuses the window that has it open, else opens a new one, and records it in
	/// recents. Returns the window, or <c>null</c> after saying why it can't be opened (its recents entry is pruned).
	/// </summary>
	internal WorkspaceWindow? OpenOrFocus(Workspace workspace) {
		if (Services.Machines.Problem(workspace) is { } problem) {
			Recents.Remove(workspace);
			string message = $"Couldn't open {workspace.Label}";
			if (Frontmost is { } front) {
				front.Notify("warn", $"{message}: {problem}");
			} else {
				using var alert = new NSAlert { AlertStyle = NSAlertStyle.Warning, MessageText = message, InformativeText = problem };
				alert.RunModal();
			}

			_welcome?.RefreshRecents(); // drop the dead row if the welcome screen is showing it
			return null;
		}

		var existing = _windows.FirstOrDefault(window => window.Shows(workspace));
		Recents.Add(existing?.Workspace ?? workspace);
		if (existing is not null) {
			Focus(existing);
			CloseWelcome();
			return existing;
		}

		var window = new WorkspaceWindow(this, workspace);
		_windows.Add(window);
		_lastActive = window;
		CloseWelcome();
		return window;
	}

	/// <summary>Closes the windows whose workspace <paramref name="window"/> shows too, now that it knows its repo's origin.</summary>
	internal void CloseReplaced(WorkspaceWindow window) {
		foreach (var other in _windows.Where(other => other != window && window.Shows(other.Workspace)).ToArray()) {
			other.Window.Close();
		}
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
	private void CloseWelcome() {
		_welcome?.Window.Close();
		_welcome = null;
	}

	private void Focus(WorkspaceWindow window) {
		_lastActive = window;
		NSApplication.SharedApplication.Activate();
		window.Window.MakeKeyAndOrderFront(null);
	}
}
