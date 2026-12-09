using Microsoft.Web.WebView2.WinForms;
using Weavie.Core.Configuration;

namespace Weavie.Win.Hosting;

/// <summary>Keeps WebView2's built-in zoom gestures and its per-site navigation state in sync with the device zoom.</summary>
internal static class WebViewZoom {
	internal static void Attach(WebView2 view, SettingsStore settings) {
		bool navigating = true;
		view.CoreWebView2.NavigationStarting += (_, _) => navigating = true;
		view.CoreWebView2.NavigationCompleted += (_, _) => {
			view.ZoomFactor = settings.RequireInt(WindowZoom.Percent) / 100.0;
			navigating = false;
		};
		view.ZoomFactorChanged += (_, _) => {
			if (navigating) {
				return;
			}
			long percent = (long)Math.Round(view.ZoomFactor * 100);
			long saved = settings.RequireInt(WindowZoom.Percent);
			if (percent != saved) {
				try {
					WindowZoom.SetPercent(settings, percent);
				} catch (Exception ex) {
					view.ZoomFactor = saved / 100.0;
					MessageBox.Show(view, ex.Message, "Window Zoom", MessageBoxButtons.OK, MessageBoxIcon.Warning);
				}
			}
		};

		// WebView2's built-in Ctrl+0 restores the last programmatic factor. Send it to the page's binding
		// resolver even with focus in a preview frame, after WebView2 releases its synchronous key handler.
		view.KeyDown += (_, e) => {
			if (e.Modifiers == Keys.Control && e.KeyCode is Keys.D0 or Keys.NumPad0) {
				e.Handled = true;
				view.BeginInvoke(async () => {
					try {
						await view.ExecuteScriptAsync(
							"(document.activeElement ?? document).dispatchEvent(new KeyboardEvent('keydown',{key:'0',ctrlKey:true,bubbles:true,cancelable:true}))");
					} catch (Exception ex) {
						WinUiFailure.Report(ex);
					}
				});
			}
		};
	}
}
