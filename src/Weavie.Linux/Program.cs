using Weavie.Core;
using Weavie.Hosting.Desktop;
using Weavie.Linux;
using Weavie.Linux.Hosting;
using Weavie.Linux.Native;

const string instanceName = "desktop";
var launch = LaunchArguments.Parse(args);
var ready = new TaskCompletionSource<LinuxApp>(TaskCreationOptions.RunContinuationsAsynchronously);
var instance = new InstanceServer(
	WeaviePaths.Root,
	instanceName,
	async (request, ct) => {
		var running = await ready.Task.WaitAsync(ct).ConfigureAwait(false);
		return await running.TakeAsync(request, ct).ConfigureAwait(false);
	},
	LinuxApp.Log);

// Before any GTK or graphics setup, which a launch that hands itself to the running app never needs. Blocking, not
// awaited: an async entry point resumes on the thread pool, and gtk_init, the web view and the main loop must run
// on the process main thread.
var role = SingleInstance.EnterAsync(
	instance,
	() => InstanceClient.OfferAsync(WeaviePaths.Root, instanceName, launch.Paths, CancellationToken.None),
	quitLimit: TimeSpan.FromSeconds(30),
	CancellationToken.None).GetAwaiter().GetResult();
if (role == LaunchRole.HandedOver) {
	return 0;
}

if (role == LaunchRole.Unanswered) {
	InitializeGtk();
	Alert.ShowAndWait(
		"Weavie is already running, but it isn't answering",
		"Quit it or wait until it answers, then open Weavie again.");
	return 1;
}

LinuxGraphicsCompatibility.Apply();
// Before GTK: the display-sync library only wins symbol resolution while libdrm is still unloaded.
DisplaySync.Load();
LinuxDesktopIdentity.EnsureInstalled();
InitializeGtk();
DisplaySync.TrackMonitors();
if (!GStreamer.HasAutoAudioSink()) {
	Alert.ShowAndWait(
		"Missing Audio Plugin",
		"Weavie may freeze or crash because GStreamer's 'autoaudiosink' element is missing. "
		+ "Install GStreamer Good Plug-ins, then restart Weavie.\n\n"
		+ "Debian/Ubuntu: gstreamer1.0-plugins-good\nFedora: gstreamer1-plugins-good\nArch: gst-plugins-good");
}

var app = new LinuxApp(instance);
using var lifetime = new PosixApplicationLifetime(LinuxApp.Ui, app.Quit);
app.Start(launch.Paths);
ready.SetResult(app);
GtkMain.Run();
app.Shutdown();
return 0;

// The desktop names every window, dialogs included, after the program and gives it this icon.
static void InitializeGtk() {
	GLib.g_set_prgname(LinuxDesktopIdentity.AppId);
	Gtk.gtk_init();
	Gtk.gtk_window_set_default_icon_name(LinuxDesktopIdentity.AppId);
}
