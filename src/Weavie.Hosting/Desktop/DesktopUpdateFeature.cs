using System.Diagnostics;
using System.Text.Json;
using Weavie.Hosting.Messaging;

namespace Weavie.Hosting.Desktop;

internal sealed record DesktopUpdateSnapshot(int InstalledBuild, string InstalledVersion, string Mode, string Channel,
	string Phase, int? EligibleBuild, int? NewestBuild, int? WorkerCeiling, bool IsChecking) {
	public string? Detail { get; init; }
	public int? DownloadingBuild { get; init; }
	public DesktopInstallOffer? ReadyToInstall { get; init; }
	public string? DownloadError { get; init; }
	public DesktopInstallRecovery? InstallRecovery { get; init; }
	public string? ManualReleaseUrl { get; init; }
	public string InstallOnQuit { get; init; } = nameof(DesktopInstallOnQuit.None);
	public bool IgnoreServerVersions { get; init; }
}

internal sealed record DesktopUpdateDownloadRequest(DesktopUpdateChannel Channel, int Build);
internal sealed record DesktopUpdateOnQuitRequest(DesktopUpdateChannel Channel);

/// <summary>Attaches one native page to the process-wide desktop update state.</summary>
internal sealed partial class DesktopUpdateFeature : IDisposable {
	private readonly HostMessageBus _host;
	private readonly DesktopUpdateCoordinator _updates;
	private readonly MessageFeatureChannel _feature;
	private readonly IDisposable[] _handlers;

	internal DesktopUpdateFeature(HostMessageBus host, DesktopUpdateCoordinator updates, DesktopRestartWindow window) {
		_host = host;
		_updates = updates;
		_feature = host.Feature("desktopUpdates");
		_handlers = [
			_feature.HandleOwned("status", MessageActivity.ActionFailed("Reading desktop updates"),
				WireJson.Default.EmptyPayload, WireJson.Default.DesktopUpdateSnapshot, (_, page, _) => {
					RequireLocal(page);
					return Task.FromResult(_updates.Snapshot());
				}),
			_feature.HandleOwned("usableStartup", MessageActivity.NoDeadline("Finishing the desktop update"),
				WireJson.Default.EmptyPayload, AcknowledgeStartupAsync),
			_feature.HandleKeyedOwned("check", _ => MessageActivity.NoDeadline("Checking for desktop updates"),
				WireJson.Default.EmptyPayload, WireJson.Default.DesktopUpdateSnapshot, _ => "desktop-update-check", async (_, page, ct) => {
					RequireLocal(page);
					await _updates.CheckAsync(ct).ConfigureAwait(false);
					return _updates.Snapshot();
				}),
			_feature.HandleKeyedOwned("download", _ => MessageActivity.NoDeadline("Downloading a desktop update"),
				WireJson.Default.DesktopUpdateDownloadRequest, WireJson.Default.DesktopUpdateSnapshot, _ => "desktop-update-download", async (request, page, ct) => {
					RequireLocal(page);
					await _updates.DownloadAsync(request.Channel, request.Build, ct).ConfigureAwait(false);
					return _updates.Snapshot();
				}),
			_feature.HandleOwned("nextQuit", MessageActivity.ActionFailed("Scheduling a desktop update"),
				WireJson.Default.DesktopUpdateOnQuitRequest, WireJson.Default.DesktopUpdateSnapshot, (request, page, _) => {
					RequireLocal(page);
					_updates.InstallOnNextQuit(request.Channel);
					return Task.FromResult(_updates.Snapshot());
				}),
			_feature.HandleOwned("reviewRestart", MessageActivity.ActionFailed("Checking windows for work that a restart could interrupt"),
				WireJson.Default.DesktopInstallOffer, WireJson.Default.DesktopRestartReview, ReviewRestartAsync),
			_feature.HandleOwnedAfterResponse("requestRestart", MessageActivity.ActionFailed("Rechecking work before a desktop restart"),
				WireJson.Default.DesktopRestartRequest, WireJson.Default.DesktopRestartConfirmation, ConfirmRestartAsync),
			_feature.HandleOwned("openRelease", MessageActivity.ActionFailed("Opening Weavie releases"),
				WireJson.Default.EmptyPayload, (_, page, _) => {
					RequireLocal(page);
					using var browser = Process.Start(new ProcessStartInfo(DesktopUpdateStatus.ReleasePage) { UseShellExecute = true });
					return Task.CompletedTask;
				}),
			_updates.RestartRisks.Register(window, ct => ProbeWindowAsync(window, ct)),
		];
		_updates.StatusChanged += Publish;
		_updates.PreferencesChanged += Publish;
	}

	internal string BootstrapScript() =>
		$"window.__WEAVIE_DESKTOP_UPDATES__ = {JsonSerializer.Serialize(_updates.Snapshot(), WireJson.Default.DesktopUpdateSnapshot)};";

	internal static void RequireLocal(MessagePeer page) {
		if (!IsLocal(page)) {
			throw new InvalidOperationException("Only the local desktop window can access desktop updates.");
		}
	}

	private static bool IsLocal(MessagePeer page) => page.Transport == WebPeer.Native && page.Home?.Device is null;

	private Task AcknowledgeStartupAsync(EmptyPayload _, MessagePeer page, CancellationToken ct) {
		RequireLocal(page);
		string executable = Environment.ProcessPath ?? throw new IOException("Cannot locate the running Weavie installation.");
		var home = page.Home;
		return Task.Run(() => new DesktopInstallStartup(DesktopInstallReceipts.ForUser()).AcknowledgeAsync(
			executable, _updates.Installed, Show, ct), ct);

		async Task<bool> Show(DesktopInstallNotice notice, CancellationToken token) {
			if (!page.IsConnected || !ReferenceEquals(home, page.Home)) {
				return false;
			}
			var receipt = await _host.RequestAsync(page.Transport, "desktopUpdates", "installOutcome",
				WireJson.Default.DesktopInstallNotice, WireJson.Default.DesktopInstallNoticeReceipt, notice, token).ConfigureAwait(false);
			return receipt.Shown;
		}
	}

	private void Publish() {
		if (_host.TryGetPeer(WebPeer.Native, out var page) && IsLocal(page)) {
			_feature.Target(page).Publish("changed", WireJson.Default.DesktopUpdateSnapshot, _updates.Snapshot());
		}
	}

	public void Dispose() {
		_updates.StatusChanged -= Publish;
		_updates.PreferencesChanged -= Publish;
		foreach (var handler in _handlers) {
			handler.Dispose();
		}
	}
}
