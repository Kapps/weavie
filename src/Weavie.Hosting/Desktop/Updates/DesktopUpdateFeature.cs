using System.ComponentModel;
using System.Diagnostics;
using Weavie.Core.Configuration;
using Weavie.Hosting.Messaging;

namespace Weavie.Hosting.Desktop.Updates;

/// <summary>One window's <c>desktopUpdate</c> messages: the page's requests to the updater, and its state back.</summary>
internal sealed class DesktopUpdateFeature : IDisposable {
	private readonly DesktopUpdater _updater;
	private readonly MessageFeatureChannel _feature;
	private readonly DesktopWindow _window;
	private readonly IDisposable[] _handlers;
	private readonly Lock _publishing = new();

	public DesktopUpdateFeature(DesktopUpdater updater, DesktopWindow window, HostMessageBus host) {
		_updater = updater;
		_feature = host.Feature("desktopUpdate");
		_window = window;
		_handlers = [
			_feature.Handle("open", MessageActivity.ActionFailed("Reading the update state"), WireJson.Default.EmptyPayload, WireJson.Default.DesktopUpdateOpened,
				(_, _) => Task.FromResult(updater.Open())),
			_feature.HandleConcurrentWithCallerProgress("check", MessageActivity.NoDeadline("Checking for updates"), WireJson.Default.UpdateCheck, WireJson.Default.Boolean,
				async (request, _) => {
					await updater.CheckAsync(request.Download).ConfigureAwait(false);
					return true;
				}),
			_feature.Handle("installOnQuit", MessageActivity.ActionFailed("Scheduling the update"), WireJson.Default.InstallOnQuitChoice, (choice, _) => {
				updater.InstallOnQuit(choice.On);
				return Task.CompletedTask;
			}),
			_feature.HandleConcurrentWithCallerProgress("restart", MessageActivity.NoDeadline("Restarting to update"), WireJson.Default.RestartRequest, WireJson.Default.RestartReview,
				(request, _) => updater.RestartAsync(request)),
			_feature.Handle("server", MessageActivity.ActionFailed("Reading a server's version"), WireJson.Default.ServerBuild, (server, _) => {
				updater.SetServer(window, server);
				return Task.CompletedTask;
			}),
			_feature.Handle("releasePage", MessageActivity.ActionFailed("Opening the release page"), WireJson.Default.EmptyPayload, WireJson.Default.Boolean, (_, _) => {
				string url = ReleasePage(updater.State);
				try {
					Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
				} catch (Win32Exception ex) {
					throw new InvalidOperationException($"Couldn't open {url} in a browser.", ex);
				}
				return Task.FromResult(true);
			}),
		];
		updater.Changed += Publish;
	}

	/// <summary>The notes and downloads of the build on offer, or of the channel's newest when there is none.</summary>
	internal static string ReleasePage(DesktopUpdateState state) {
		string page = state.Channel == UpdateSettings.Latest ? "tag/main-latest"
			: (state.Ready ?? state.Available ?? state.Held) is { } build ? $"tag/v{build.Version}"
			: "latest";
		return $"https://github.com/Kapps/weavie/releases/{page}";
	}

	// Changes come from several threads, and the page keeps the last state it receives.
	private void Publish() {
		lock (_publishing) {
			_feature.Publish("state", WireJson.Default.DesktopUpdateState, _updater.State);
		}
	}

	public void Dispose() {
		_updater.Changed -= Publish;
		_updater.Remove(_window);
		foreach (var handler in _handlers) {
			handler.Dispose();
		}
	}
}
