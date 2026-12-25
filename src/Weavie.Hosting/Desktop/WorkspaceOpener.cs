using Weavie.Core.Workspaces;
using Weavie.Hosting.Machines;

namespace Weavie.Hosting.Desktop;

/// <summary>A desktop window that shows a workspace.</summary>
public interface IWorkspaceWindow {
	/// <summary>What the window was opened on.</summary>
	Workspace Workspace { get; }

	/// <summary>Whether opening <paramref name="workspace"/> should come to this window.</summary>
	bool Shows(Workspace workspace);
}

/// <summary>What opening a workspace needs of a desktop app. UI thread only.</summary>
public interface IWorkspaceApp<TWindow> where TWindow : class, IWorkspaceWindow {
	/// <summary>The windows open now.</summary>
	IEnumerable<TWindow> Workspaces { get; }

	/// <summary>Brings the home screen's recent list up to date, when it is showing.</summary>
	void RefreshHome();

	/// <summary>Closes the home screen, when it is showing.</summary>
	void CloseHome();

	/// <summary>Tells the user <paramref name="message"/> in the window they are using.</summary>
	void Tell(string level, string message, string detail);
}

/// <summary>Opening a workspace, the same on every desktop: one window each, remembered in the recent list. UI thread only.</summary>
public sealed class WorkspaceOpener<TWindow>(IWorkspaceApp<TWindow> app, RemoteMachines machines, RecentWorkspaces recents)
	where TWindow : class, IWorkspaceWindow {
	/// <summary>
	/// Shows <paramref name="workspace"/>: <paramref name="focus"/> on the window that has it open, or what
	/// <paramref name="create"/> returns. Null when it can't be opened, which the user is told.
	/// </summary>
	public TWindow? Open(Workspace workspace, Action<TWindow> focus, Func<TWindow?> create) {
		ArgumentNullException.ThrowIfNull(workspace);
		ArgumentNullException.ThrowIfNull(focus);
		ArgumentNullException.ThrowIfNull(create);
		if (machines.Problem(workspace) is { } problem) {
			recents.Remove(workspace);
			app.RefreshHome();
			app.Tell("warn", $"Couldn't open {workspace.Label}", problem);
			return null;
		}

		var window = app.Workspaces.FirstOrDefault(open => open.Shows(workspace));
		if (window is not null) {
			focus(window);
		} else if ((window = create()) is null) {
			return null;
		}

		recents.Add(window.Workspace);
		app.CloseHome();
		return window;
	}
}
