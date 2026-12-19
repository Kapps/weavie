using Weavie.Hosting.Messaging;

namespace Weavie.Hosting.Desktop;

internal sealed partial class DesktopUpdateFeature {
	private RestartReview? _restartReview;

	private async Task<DesktopRestartWindowProbe> ProbeWindowAsync(DesktopRestartWindow window, CancellationToken ct) {
		var page = RequireReviewPage(window);
		var home = page.Home;
		EmptyPayload? response;
		try {
			response = await _host.RequestAsync(WebPeer.Native, "desktopUpdates", "reviewWindow",
				WireJson.Default.EmptyPayload, WireJson.Default.EmptyPayload, EmptyPayload.Value, ct).ConfigureAwait(false);
		} catch (Exception ex) when (ex is not OperationCanceledException) {
			throw new InvalidOperationException(MissingWindowMessage(window), ex);
		}
		_ = response ?? throw new InvalidOperationException(MissingWindowMessage(window));
		return new(token => window.Ui.InvokeAsync(() => {
			token.ThrowIfCancellationRequested();
			if (!ReferenceEquals(page, RequireReviewPage(window)) || !ReferenceEquals(page.Home, home)) {
				throw new InvalidOperationException(MissingWindowMessage(window));
			}
			return Task.FromResult(window.ReadLocalWork());
		}, token));
	}

	private MessagePeer RequireReviewPage(DesktopRestartWindow window) =>
		_host.TryGetPeer(WebPeer.Native, out var page) && page.IsConnected && IsLocal(page)
			? page : throw new InvalidOperationException(MissingWindowMessage(window));

	private static string MissingWindowMessage(DesktopRestartWindow window) =>
		$"The “{window.Label}” window did not respond. Check that window before restarting.";

	private async Task<DesktopRestartReview> ReviewRestartAsync(DesktopInstallOffer offer, MessagePeer page, CancellationToken ct) {
		RequireLocal(page);
		_restartReview = null;
		_updates.ValidateRestartOffer(offer);
		var home = page.Home;
		var snapshot = await _updates.RestartRisks.CaptureAsync(ct).ConfigureAwait(false);
		return PresentReview(offer, page, home, snapshot);
	}

	private async Task<ResponseWithCompletion<DesktopRestartConfirmation>> ConfirmRestartAsync(DesktopRestartRequest request, MessagePeer page, CancellationToken ct) {
		RequireLocal(page);
		var previous = _restartReview;
		if (previous is null || previous.Id != request.ReviewId || !ReferenceEquals(previous.Page, page)
			|| !ReferenceEquals(previous.Home, page.Home)) {
			throw new InvalidOperationException("The restart review expired. Review the current work before restarting.");
		}
		_restartReview = null;
		_updates.ValidateRestartOffer(previous.Offer);
		var current = await _updates.RestartRisks.CaptureAsync(ct).ConfigureAwait(false);
		if (!previous.Snapshot.Matches(current)) {
			return new(new(PresentReview(previous.Offer, page, previous.Home, current)), static _ => Task.CompletedTask);
		}
		RequireCurrentPage(page, previous.Home);
		ct.ThrowIfCancellationRequested();
		bool IsCurrent() => page.IsConnected && ReferenceEquals(page.Home, previous.Home);
		void Reject(DesktopRestartRejection rejection) {
			if (IsCurrent()) {
				_feature.Target(page).Publish("restartRejected", WireJson.Default.DesktopRestartRejection, rejection);
			}
		}
		return new(new(null), token => {
			if (!token.IsCancellationRequested && IsCurrent()) {
				try {
					_updates.RequestRestart(new(previous.Offer, current, IsCurrent, Reject));
				} catch (InvalidOperationException ex) {
					Reject(new(ex.Message, ReviewAgain: false));
				}
			}
			return Task.CompletedTask;
		});
	}

	private DesktopRestartReview PresentReview(DesktopInstallOffer offer, MessagePeer page, PageHome? home, DesktopRestartSnapshot snapshot) {
		RequireCurrentPage(page, home);
		_updates.ValidateRestartOffer(offer);
		var id = Guid.NewGuid();
		_restartReview = new(id, page, home, offer, snapshot);
		return new(id, [.. snapshot.Risks.Select(risk => risk.Row)]);
	}

	private static void RequireCurrentPage(MessagePeer page, PageHome? home) {
		if (!page.IsConnected || !ReferenceEquals(page.Home, home)) {
			throw new InvalidOperationException("The requesting window changed. Review the current work before restarting.");
		}
	}

	private sealed record RestartReview(Guid Id, MessagePeer Page, PageHome? Home, DesktopInstallOffer Offer, DesktopRestartSnapshot Snapshot);
}
