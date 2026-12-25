using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Weavie.Linux.Native;

/// <summary>
/// P/Invoke into GLib / GObject / GIO — signal connection, object lifetime, the main-loop idle queue (to
/// marshal work onto the GTK thread), and the in-memory input stream answering <c>app://</c> requests.
/// </summary>
internal static partial class GLib {
	private const string GObject = "libgobject-2.0.so.0";
	private const string GLibCore = "libglib-2.0.so.0";
	private const string Gio = "libgio-2.0.so.0";

	[LibraryImport(GObject, StringMarshalling = StringMarshalling.Utf8)]
	internal static partial ulong g_signal_connect_data(
		IntPtr instance, string detailedSignal, IntPtr handler, IntPtr data, IntPtr destroyData, int connectFlags);

	[LibraryImport(GObject)]
	internal static partial void g_signal_handler_disconnect(IntPtr instance, ulong handlerId);

	/// <summary>
	/// Connects <paramref name="handler"/> and keeps it alive for as long as the connection: until it is disconnected or
	/// <paramref name="instance"/> is gone. <paramref name="function"/> is the handler's own function pointer, taken where
	/// its delegate type is known so that Native AOT compiles the marshalling for it.
	/// </summary>
	internal static unsafe ulong Connect(IntPtr instance, string signal, Delegate handler, IntPtr function) =>
		g_signal_connect_data(
			instance, signal, function, GCHandle.ToIntPtr(GCHandle.Alloc(handler)),
			(IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void>)&ReleaseHandler, 0);

	[UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
	private static void ReleaseHandler(IntPtr data, IntPtr closure) => GCHandle.FromIntPtr(data).Free();

	[LibraryImport(GObject)]
	internal static partial void g_object_unref(IntPtr obj);

	/// <summary><c>G_TYPE_STRING</c> (fundamental type 16, shifted by <c>G_TYPE_FUNDAMENTAL_SHIFT</c>).</summary>
	internal const nuint TypeString = 16 << 2;

	/// <summary>A <c>GValue</c>: its type, then two 8-byte data words.</summary>
	[StructLayout(LayoutKind.Sequential)]
	internal struct GValue {
		public nuint Type;
		public long Data0;
		public long Data1;
	}

	[LibraryImport(GObject)]
	internal static partial IntPtr g_value_init(ref GValue value, nuint type);

	[LibraryImport(GObject)]
	internal static partial IntPtr g_value_get_string(ref GValue value);

	[LibraryImport(GObject)]
	internal static partial void g_value_unset(ref GValue value);

	[LibraryImport(GObject, StringMarshalling = StringMarshalling.Utf8)]
	internal static partial void g_object_get_property(IntPtr obj, string propertyName, ref GValue value);

	/// <summary>Reads a string property; null when unset.</summary>
	internal static string? GetStringProperty(IntPtr obj, string propertyName) {
		var value = default(GValue);
		_ = g_value_init(ref value, TypeString);
		try {
			g_object_get_property(obj, propertyName, ref value);
			return Marshal.PtrToStringUTF8(g_value_get_string(ref value));
		} finally {
			g_value_unset(ref value);
		}
	}

	[LibraryImport(GObject)]
	internal static partial void g_value_set_enum(ref GValue value, int enumValue);

	[LibraryImport(GObject)]
	internal static partial void g_value_set_object(ref GValue value, IntPtr obj);

	[LibraryImport(GObject, StringMarshalling = StringMarshalling.Utf8)]
	private static partial IntPtr g_object_new_with_properties(nuint type, uint count, string[] names, ref GValue values);

	/// <summary>Constructs an object with one construct-time property, then releases the value.</summary>
	internal static IntPtr NewObject(nuint type, string propertyName, ref GValue value) {
		try {
			return g_object_new_with_properties(type, 1, [propertyName], ref value);
		} finally {
			g_value_unset(ref value);
		}
	}

	[LibraryImport(GObject)]
	internal static partial IntPtr g_type_name_from_instance(IntPtr instance);

	[LibraryImport(GLibCore, StringMarshalling = StringMarshalling.Utf8)]
	internal static partial void g_set_prgname(string prgname);

	[LibraryImport(GLibCore)]
	internal static partial void g_free(IntPtr mem);

	/// <summary>Frees a GError an async <c>_finish</c> reported (a cancelled picker reports one) and clears it.</summary>
	[LibraryImport(GLibCore)]
	internal static partial void g_clear_error(ref IntPtr error);

	[LibraryImport(GLibCore)]
	internal static partial uint g_idle_add(IntPtr function, IntPtr data);

	[LibraryImport(GLibCore)]
	internal static partial IntPtr g_main_loop_new(IntPtr context, [MarshalAs(UnmanagedType.Bool)] bool isRunning);

	[LibraryImport(GLibCore)]
	internal static partial void g_main_loop_run(IntPtr loop);

	[LibraryImport(GLibCore)]
	internal static partial void g_main_loop_quit(IntPtr loop);

	[LibraryImport(GLibCore)]
	internal static partial void g_main_loop_unref(IntPtr loop);

	/// <summary><c>G_PRIORITY_DEFAULT</c>.</summary>
	internal const int PriorityDefault = 0;

	/// <summary><c>G_IO_IN</c> — the descriptor has data to read.</summary>
	internal const int IoIn = 1;

	/// <summary>Watches a file descriptor on the main loop; returns the source id (remove with <see cref="g_source_remove"/>).</summary>
	[LibraryImport(GLibCore)]
	internal static partial uint g_unix_fd_add_full(
		int priority, int fd, int condition, IntPtr function, IntPtr data, IntPtr notify);

	[LibraryImport(GLibCore)]
	[return: MarshalAs(UnmanagedType.Bool)]
	internal static partial bool g_source_remove(uint sourceId);

	/// <summary>Borrowed pointer to a GBytes' data; valid until the GBytes is unreffed.</summary>
	[LibraryImport(GLibCore)]
	internal static partial IntPtr g_bytes_get_data(IntPtr bytes, out nuint size);

	[LibraryImport(GLibCore)]
	internal static partial void g_bytes_unref(IntPtr bytes);

	[LibraryImport(Gio)]
	internal static partial IntPtr g_memory_input_stream_new_from_data(IntPtr data, nint len, IntPtr destroy);

	[LibraryImport(Gio)]
	internal static partial IntPtr g_cancellable_new();

	[LibraryImport(Gio)]
	internal static partial void g_cancellable_cancel(IntPtr cancellable);

	/// <summary>A GFile's local path as a newly-allocated string (free with <see cref="g_free"/>), or NULL.</summary>
	[LibraryImport(Gio)]
	internal static partial IntPtr g_file_get_path(IntPtr file);

	[LibraryImport(Gio)]
	internal static partial uint g_list_model_get_n_items(IntPtr model);

	/// <summary>The item at <paramref name="position"/>, owning a reference the caller must release.</summary>
	[LibraryImport(Gio)]
	internal static partial IntPtr g_list_model_get_item(IntPtr model, uint position);
}
