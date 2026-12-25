using System.Runtime.InteropServices;

namespace Weavie.Linux.Native;

/// <summary>
/// The desktop's Open Folder picker over one window. The app keeps running while it is up, so the other windows stay
/// usable and quitting doesn't wait for an answer. GTK main thread only.
/// </summary>
internal sealed class FolderPicker {
	private static readonly AsyncReadyCallback Finished = OnFinished;

	private readonly IntPtr _cancellable = GLib.g_cancellable_new();
	private readonly Action<string?> _done;

	/// <summary>Shows the picker; <paramref name="done"/> gets the chosen folder, or null when there is none, exactly once.</summary>
	internal FolderPicker(IntPtr parent, Action<string?> done) {
		_done = done;
		IntPtr dialog = Gtk.gtk_file_dialog_new();
		Gtk.gtk_file_dialog_set_title(dialog, "Open Folder");
		Gtk.gtk_file_dialog_select_folder(
			dialog, parent, _cancellable, Marshal.GetFunctionPointerForDelegate(Finished), GCHandle.ToIntPtr(GCHandle.Alloc(this)));
		GLib.g_object_unref(dialog);
	}

	/// <summary>Takes the picker down without a choice.</summary>
	internal void Cancel() => GLib.g_cancellable_cancel(_cancellable);

	private static void OnFinished(IntPtr dialog, IntPtr result, IntPtr userData) {
		var handle = GCHandle.FromIntPtr(userData);
		var picker = (FolderPicker)handle.Target!;
		handle.Free();
		string? chosen = ChosenPath(dialog, result);
		GtkMain.Invoke(() => {
			GLib.g_object_unref(picker._cancellable);
			picker._done(chosen);
		});
	}

	// Cancelling the picker is reported as an error, so a null folder and a reported error both mean "no choice".
	private static string? ChosenPath(IntPtr dialog, IntPtr result) {
		IntPtr folder = Gtk.gtk_file_dialog_select_folder_finish(dialog, result, out IntPtr error);
		GLib.g_clear_error(ref error);
		if (folder == IntPtr.Zero) {
			return null;
		}

		IntPtr path = GLib.g_file_get_path(folder);
		GLib.g_object_unref(folder);
		string? chosen = Marshal.PtrToStringUTF8(path);
		GLib.g_free(path);
		return chosen;
	}
}
