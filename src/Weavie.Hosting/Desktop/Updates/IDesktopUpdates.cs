using Weavie.Hosting.Messaging;

namespace Weavie.Hosting.Desktop.Updates;

/// <summary>This process's part in updating the desktop app on this device.</summary>
public interface IDesktopUpdates {
	/// <summary>
	/// Replaces the app if the user asked for it. Call once everything else is shut down, as the process's last act;
	/// <paramref name="allowSuccessor"/> lets the restarted copy outlive this process.
	/// </summary>
	void InstallOnExit(Action allowSuccessor);

	/// <summary>Serves a page's update control for as long as its window is open.</summary>
	/// <param name="host">The page's message bus.</param>
	/// <param name="risks">What a restart would end in this window.</param>
	/// <param name="quit">Quits the whole app, after the message being handled is answered.</param>
	internal IDisposable Attach(HostMessageBus host, Func<IReadOnlyList<RestartRisk>> risks, Action quit);
}

/// <summary>A process that isn't an installed desktop app: its pages show no update control.</summary>
public sealed class NoDesktopUpdates : IDesktopUpdates {
	/// <summary>The shared instance.</summary>
	public static NoDesktopUpdates Instance { get; } = new();

	/// <inheritdoc/>
	public void InstallOnExit(Action allowSuccessor) { }

	IDisposable IDesktopUpdates.Attach(HostMessageBus host, Func<IReadOnlyList<RestartRisk>> risks, Action quit) =>
		host.Feature("desktopUpdate").Handle(
			"open", MessageActivity.Droppable("Reading the update state"), WireJson.Default.EmptyPayload, WireJson.Default.DesktopUpdateOpened,
			(_, _) => Task.FromResult(new DesktopUpdateOpened(null, null)));
}
