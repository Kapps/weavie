using AppKit;
using Foundation;
using Weavie.Hosting;
using Weavie.Hosting.Desktop;
using Weavie.Mac;
using Weavie.Mac.Hosting;

NSApplication.Init();

var app = NSApplication.SharedApplication;
app.ActivationPolicy = NSApplicationActivationPolicy.Regular;
string executable = Environment.ProcessPath ?? throw new IOException("The Mac desktop executable could not be located.");
string resources = NSBundle.MainBundle.ResourcePath ?? throw new InvalidOperationException("No bundle resource path.");
var package = HostServices.ReadDesktopPackage(resources);
DesktopInstallLock? lease;
try {
	lease = package is null ? null : DesktopInstallLock.EnterApplication(executable, package);
} catch (DesktopInstallationBusyException ex) {
	MacUiFailure.ShowUpdateError(ex.Message);
	return 1;
}
using var applicationLease = lease;
app.Delegate = new AppDelegate { Package = package };
using var lifetime = new PosixApplicationLifetime(
	new DelegateUiDispatcher(app.BeginInvokeOnMainThread), () => app.Terminate(app));
app.Run();
return 0;
