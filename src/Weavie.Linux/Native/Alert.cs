namespace Weavie.Linux.Native;

/// <summary>A native message with one button, for when no page is there to show it.</summary>
internal static class Alert {
	/// <summary>Shows the message over <paramref name="parent"/> and returns at once.</summary>
	internal static void Show(IntPtr parent, string message, string detail) {
		IntPtr dialog = Create(message, detail);
		Gtk.gtk_alert_dialog_show(dialog, parent);
		GLib.g_object_unref(dialog);
	}

	/// <summary>Shows the message and returns once it is dismissed.</summary>
	internal static void ShowAndWait(string message, string detail) {
		IntPtr dialog = Create(message, detail);
		_ = MainLoopWait.For(
			callback => Gtk.gtk_alert_dialog_choose(dialog, IntPtr.Zero, IntPtr.Zero, callback, IntPtr.Zero),
			result => {
				int button = Gtk.gtk_alert_dialog_choose_finish(dialog, result, out IntPtr error);
				GLib.g_clear_error(ref error);
				return button;
			});
		GLib.g_object_unref(dialog);
	}

	private static IntPtr Create(string message, string detail) {
		IntPtr dialog = Gtk.gtk_alert_dialog_new(string.Empty);
		Gtk.gtk_alert_dialog_set_message(dialog, message);
		Gtk.gtk_alert_dialog_set_detail(dialog, detail);
		Gtk.gtk_alert_dialog_set_modal(dialog, true);
		return dialog;
	}
}
