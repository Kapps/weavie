using Weavie.Win.Hosting;

namespace Weavie.Win;

internal sealed partial class WorkspaceWindow {
	private Task _initializationTask = Task.CompletedTask;
	private bool _closeCommitted;

	internal bool IsClosing { get; private set; }

	protected override void OnFormClosing(FormClosingEventArgs e) {
		base.OnFormClosing(e);
		if (e.Cancel) {
			ClosedToWelcome = false;
			_app.CloseVetoed();
			return;
		}
		SaveWindowState();
		if (_closeCommitted) {
			return;
		}

		e.Cancel = true;
		if (IsClosing) {
			return;
		}

		IsClosing = true;
		_app.WorkspaceClosing();
		// A web title-bar close arrives inside WebView2's callback; unwind it before tearing the view down.
		BeginInvoke((Action)FinishCloseAsync);
	}

	private async void FinishCloseAsync() {
		Exception? failure = null;
		try {
			await _initializationTask;
		} catch (Exception ex) {
			failure = ex;
		}

		_core.Ready -= OnPageReady;
		try {
			await _core.DisposeAsync();
		} catch (Exception ex) {
			failure = ShutdownFailure.Add(failure, ex);
		}
		try {
			_notifications.Dispose();
		} catch (Exception ex) {
			failure = ShutdownFailure.Add(failure, ex);
		}

#if DEBUG
		try {
			_devBringUp?.Dispose();
		} catch (Exception ex) {
			failure = ShutdownFailure.Add(failure, ex);
		}
#endif
		try {
			_bridge.Dispose();
		} catch (Exception ex) {
			failure = ShutdownFailure.Add(failure, ex);
		}

		_dispatcher.Close();
		try {
			_webView.Dispose();
		} catch (Exception ex) {
			failure = ShutdownFailure.Add(failure, ex);
		}

		if (failure is not null) {
			_app.RecordCloseFailure();
		}
		_closeCommitted = true;
		Close();
		ShutdownFailure.ThrowIfAny(failure);
	}
}
