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

	/// <summary>Opens a window onto <paramref name="root"/> at its saved size and starts loading the workspace.</summary>
	internal WorkspaceWindow(LinuxApp app, string root, string? activationToken)
		: base(app, $"{WorkspaceNaming.Label(root)} — weavie") {
		_notifications = app.Notifications.CreateChannel();
		_core = new HostCore(
			new LinuxPlatform(Bridge, app.Recents, this, _notifications),
			app.Services,
			root,
			WorkspaceHttpServerOptions.Native(LinuxApp.WebRoot),
			UnavailableWorkspaceWebSocketBridge.Instance);

		// Linux can't enumerate monitor work-areas (no GDK binding), so the on-screen guard is inert and saved
		// bounds are trusted; the empty screen list leaves it that way. Only the size and maximized state are
		// applied — GTK 4 has no client-side window positioning on either backend.
		var placement = WindowPlacement.Resolve(_core.SavedWindow, [], 1280, 840);
		Show(placement.Width, placement.Height, placement is { UseSaved: true, Maximized: true }, activationToken);
		_core.AttachPageZoom(this);
		_core.Ready += PushState;
		_ = LoadAsync();
	}

	/// <summary>The folder this window shows.</summary>
	internal string Root => _core.HomeFolder;

	/// <summary>This window's workspace identity (path-derived), so opening its folder again finds it.</summary>
	internal WorkspaceId Id => _core.Id;

	/// <summary>Reveals <paramref name="file"/> in this window once its page can show it.</summary>
	internal void RevealFile(string file) => _core.RequestOpenPath(file);

	/// <summary>Shows a transient notification in this window's page.</summary>
	internal void Notify(string level, string message) => _core.Notify(level, message);

	void IShellMenuActions.ShowOpenFolderPicker() => PickFolder();

	void IShellMenuActions.OpenWorkspace(string path) => App.Open(path);

	void IShellMenuActions.CloseWindow() => App.Close(this, home: true);

	void IShellMenuActions.Quit() => App.Quit();

	/// <inheritdoc/>
	protected override void PushState(bool maximized, bool active) => _core.PushWindowState(maximized, active);

	/// <inheritdoc/>
	protected override async Task EndAsync() {
		_core.Ready -= PushState;
		_core.SaveWindow(CaptureGeometry());
		try {
			// Off the main thread, which the other windows need while the agents here shut down.
			await Task.Run(() => _core.DisposeAsync().AsTask()).ConfigureAwait(false);
		} finally {
			_notifications.Dispose();
		}
	}

	private async Task LoadAsync() {
		try {
			await Task.Run(new WebAppLauncher(this, _core).LaunchBundleAsync).ConfigureAwait(false);
		} catch (Exception ex) {
			App.ReportLoadFailure(this, ex);
		}
	}

	/// <summary>
	/// Snapshots the current geometry. A maximized or hidden window is not reporting the bounds to restore to
	/// — hidden it reports nothing at all — so the last ones it did report stand.
	/// </summary>
	private LayoutGeometry CaptureGeometry() {
		var (width, height, maximized) = Measure();
		if ((maximized || width == 0 || height == 0) && _core.SavedWindow is { } prior) {
			return prior with { Maximized = maximized };
		}

		return new LayoutGeometry { X = 0, Y = 0, Width = width, Height = height, Maximized = maximized };
	}
}
