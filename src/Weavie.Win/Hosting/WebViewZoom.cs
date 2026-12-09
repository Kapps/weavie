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

		// Accelerators target the focused frame. Resolve window zoom through the app document even when
		// typing inside a preview. WebView2 releases its synchronous key handler before script can run.
		view.KeyDown += (_, e) => {
			if (!e.Control || e.Alt) return;
			string? key = e.KeyCode switch {
				Keys.Oemplus => e.Shift ? "+" : "=",
				Keys.Add => "+",
				Keys.OemMinus or Keys.Subtract when !e.Shift => "-",
				Keys.D0 or Keys.NumPad0 when !e.Shift => "0",
				_ => null,
			};
			if (key is null) return;
			e.Handled = true;
			string shift = e.Shift ? "true" : "false";
			view.BeginInvoke(async () => {
				try {
					await view.ExecuteScriptAsync(
						$"(document.activeElement ?? document).dispatchEvent(new KeyboardEvent('keydown',{{key:'{key}',ctrlKey:true,shiftKey:{shift},bubbles:true,cancelable:true}}))");
				} catch (Exception ex) {
					WinUiFailure.Report(ex);
				}
			});
		};
	}
}
