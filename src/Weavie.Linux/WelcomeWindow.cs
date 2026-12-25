using Weavie.Hosting.Web;

namespace Weavie.Linux;

/// <summary>
/// The home screen, shown while no workspace is open. The shared <see cref="WelcomeController"/> loads welcome.html and
/// serves it; opening a folder opens that workspace's window and closes this one.
/// </summary>
internal sealed class WelcomeWindow : WebWindow {
	private readonly WelcomeController _controller;

	/// <summary>Opens the home screen with the current recent workspaces.</summary>
	internal WelcomeWindow(LinuxApp app) : base(app, "weavie") {
		_controller = new WelcomeController(
			new WelcomeHost(Bridge, this, LinuxApp.Ui, this),
			app.Services,
			"app://app/welcome.html",
			() => app.Recents.Items,
			PickFolder,
			app.Open);
		Show(1000, 680, maximized: false, activationToken: null);
		_ = _controller.ShowAsync();
	}

	/// <summary>Reloads the page, so a recent workspace that is gone drops off the list.</summary>
	internal void Refresh() => _ = _controller.RefreshAsync();

	/// <inheritdoc/>
	protected override void PushState(bool maximized, bool active) => _controller.PushWindowState(maximized, active);

	/// <inheritdoc/>
	protected override Task EndAsync() {
		_controller.Detach();
		return Task.CompletedTask;
	}
}
