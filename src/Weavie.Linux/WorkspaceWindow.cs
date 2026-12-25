using Weavie.Core.Layout;
using Weavie.Core.Sessions;
using Weavie.Core.Shell;
using Weavie.Core.Workspaces;
using Weavie.Hosting;
using Weavie.Hosting.Web;
using Weavie.Linux.Hosting;
using LayoutGeometry = Weavie.Core.Layout.WindowState;

namespace Weavie.Linux;

/// <summary>One workspace in a window of its own: a thin shell over its <see cref="HostCore"/>, and its File-menu actions.</summary>
internal sealed class WorkspaceWindow : WebWindow, IShellMenuActions {
	private readonly SystemNotificationChannel _notifications;
	private readonly HostCore _core;

	// What there was to say before the page could show it; null once it can.
	private List<(string Level, string Message)>? _early = [];

	/// <summary>Opens a window onto <paramref name="workspace"/> at its saved size and starts loading the workspace.</summary>
	internal WorkspaceWindow(LinuxApp app, Workspace workspace, string? activationToken)
		: base(app, $"{workspace.Label} — weavie") {
		_notifications = app.Notifications.CreateChannel();
		_core = new HostCore(
			new LinuxPlatform(Bridge, app.Recents, this, _notifications),
			app.Services,
			workspace,
			WorkspaceHttpServerOptions.Native(LinuxApp.WebRoot),
			UnavailableWorkspaceWebSocketBridge.Instance);

		// Linux can't enumerate monitor work-areas (no GDK binding), so the on-screen guard is inert and saved
		// bounds are trusted; the empty screen list leaves it that way. Only the size and maximized state are
		// applied — GTK 4 has no client-side window positioning on either backend.
		var placement = WindowPlacement.Resolve(_core.SavedWindow, [], 1280, 840);
		Show(placement.Width, placement.Height, placement is { UseSaved: true, Maximized: true }, activationToken);
		_core.AttachPageZoom(this);
		_core.Ready += OnPageReady;
		_ = LoadAsync();
	}

	/// <summary>What this window was opened on.</summary>
	internal Workspace Workspace => _core.Workspace;

	/// <summary>Whether opening <paramref name="workspace"/> should come to this window.</summary>
	internal bool Shows(Workspace workspace) => _core.Shows(workspace);

	/// <summary>Reveals <paramref name="file"/> in this window once its page can show it.</summary>
	internal void RevealFile(string file) => _core.RequestOpenPath(file);

	/// <summary>Shows a transient notification in this window's page, once it has loaded.</summary>
	internal void Notify(string level, string message) {
		if (_early is { } early) {
			early.Add((level, message));
		} else {
			_core.Notify(level, message);
		}
	}

	void IShellMenuActions.ShowOpenFolderPicker() => PickFolder();

	void IShellMenuActions.OpenWorkspace(Workspace workspace) => App.Open(workspace);

	void IShellMenuActions.CloseWindow() => App.Close(this, home: true);

	void IShellMenuActions.Quit() => App.Quit();

	/// <inheritdoc/>
	protected override void PushState(bool maximized, bool active) => _core.PushWindowState(maximized, active);

	/// <inheritdoc/>
	protected override async Task EndAsync() {
		_core.Ready -= OnPageReady;
		var (width, height, maximized) = Measure();
		_core.SaveWindow(new LayoutGeometry { X = 0, Y = 0, Width = width, Height = height, Maximized = maximized });
		try {
			// Off the main thread, which the other windows need while the agents here shut down.
			await Task.Run(() => _core.DisposeAsync().AsTask()).ConfigureAwait(false);
		} finally {
			_notifications.Dispose();
		}
	}

	private void OnPageReady() {
		PushState();
		var early = _early;
		_early = null;
		foreach (var (level, message) in early ?? []) {
			_core.Notify(level, message);
		}
	}

	private async Task LoadAsync() {
		try {
			await Task.Run(new WebAppLauncher(this, _core).LaunchBundleAsync).ConfigureAwait(false);
			App.CloseReplaced(this);
		} catch (Exception ex) {
			App.ReportLoadFailure(this, ex);
		}
	}
}
