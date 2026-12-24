using System.Runtime.InteropServices;
using Weavie.Core;
using Weavie.Core.Configuration;
using Weavie.Core.Credentials;
using Weavie.Core.Mcp;
using Weavie.Headless;
using Weavie.Hosting;
using Weavie.Hosting.Desktop;
using Weavie.Hosting.Desktop.Updates;
using Weavie.Hosting.Web;

var launch = LaunchArguments.Parse(args);
// A launch that only hands paths to the running host exits without building a Core graph — the same
// handover the GUI hosts perform, so the harness exercises the real path.
if (launch.Paths.Count > 0
	&& (await InstanceClient.OfferAsync(WeaviePaths.Root, launch.Paths, CancellationToken.None)).Accepted) {
	return 0;
}

string wwwroot = WorkspaceHttpServerOptions.HeadlessWebRoot(AppContext.BaseDirectory);
int port = ResolvePort(args);
string workspaceOverride = ResolveWorkspace(args);
var (listen, listenError) = ListenMode.Resolve(args);
if (listen is null) {
	Console.Error.WriteLine($"[weavie-headless] {listenError}");
	return 1;
}

var dispatcher = new SerialUiDispatcher(ex => {
	Console.Error.WriteLine($"[weavie-headless] dispatched action failed: {ex}");
	Console.Error.Flush();
	// FailFast runs no exit handler, so the ending is stamped here or it reads as a kill from outside.
	ExitJournal.Record("failed: a dispatched UI action threw");
	Environment.FailFast("weavie-headless: a dispatched UI action threw", ex);
});
var bridge = new WebSocketHostBridge();
var services = HostServices.CreateDefault(new FileCredentialStore(WeaviePaths.CredentialsDir), _ => NoDesktopUpdates.Instance);
if (Environment.GetEnvironmentVariable("WEAVIE_FAKE_PRS") is { Length: > 0 } fakePrsPath && File.Exists(fakePrsPath)) {
	var fakePrs = FakePullRequests.FromFile(fakePrsPath);
	services = services with { PullRequests = fakePrs, ReviewComments = fakePrs, PullRequestDiscussion = fakePrs };
}

if (Environment.GetEnvironmentVariable("WEAVIE_FAKE_NOTION") is { Length: > 0 } fakeNotionPath && File.Exists(fakeNotionPath)) {
	services = services with { Sources = FakeNotionSource.FromFile(fakeNotionPath) };
}

string workspace = !string.IsNullOrEmpty(workspaceOverride)
	? workspaceOverride
	: services.Settings.GetString(CoreSettings.Workspace) ?? Environment.CurrentDirectory;
var http = listen is ListenMode.Remote remote
	? new WorkspaceHttpServerOptions(remote.Bind, port, remote.Token, wwwroot, true)
	: WorkspaceHttpServerOptions.Loopback(port, wwwroot);
var transport = listen is ListenMode.Remote ? HostTransport.Remote : HostTransport.Local;
await using var core = new HostCore(
	new HeadlessPlatform(bridge, dispatcher, transport),
	services,
	workspace,
	http,
	bridge);

await core.StartAsync().ConfigureAwait(false);
// Only a host serving this machine's own desktop claims the open-with endpoint. A remote worker serves a
// browser somewhere else, and claiming it there swallows every "Open With" on the machine running the
// worker: the desktop launch hands its file to a window nobody is looking at, then exits without one.
await using var instances = new InstanceServer(
	WeaviePaths.Root,
	request => DesktopHandoff.Offer(
		request.Paths,
		core.HomeFolder,
		DesktopHandoff.GitToplevel,
		core.RequestOpenPath),
	message => Console.Error.WriteLine($"[weavie-headless] {message}"));
if (transport is HostTransport.Local) {
	instances.TryStart();
}
Console.WriteLine($"[weavie-headless] workspace: {core.HomeFolder}");
Console.WriteLine($"[weavie-headless] token {core.WorkspaceAccessToken}");
Console.WriteLine($"[weavie-headless] open  {core.WorkspacePageUrl}  in a browser");
Console.Out.Flush();
using var shutdown = new CancellationTokenSource();
void Cancel(object? sender, ConsoleCancelEventArgs args) {
	args.Cancel = true;
	shutdown.Cancel();
}
Console.CancelKeyPress += Cancel;
using var termination = OperatingSystem.IsWindows()
	? null
	: PosixSignalRegistration.Create(PosixSignal.SIGTERM, context => {
		context.Cancel = true;
		shutdown.Cancel();
	});
try {
	await core.WaitForShutdownAsync().WaitAsync(shutdown.Token).ConfigureAwait(false);
} catch (OperationCanceledException) when (shutdown.IsCancellationRequested) {
	// The process signal enters the same orderly HostCore disposal as an HTTP drain.
} finally {
	Console.CancelKeyPress -= Cancel;
}

services.Dispose();
return 0;

static int ResolvePort(string[] args) {
	for (int i = 0; i < args.Length - 1; i++) {
		if (args[i] == "--port" && int.TryParse(args[i + 1], out int parsed)) {
			return parsed;
		}
	}

	return int.TryParse(Environment.GetEnvironmentVariable("WEAVIE_SERVE_PORT"), out int fromEnv) ? fromEnv : 8700;
}

static string ResolveWorkspace(string[] args) {
	for (int i = 0; i < args.Length - 1; i++) {
		if (args[i] == "--workspace") {
			return args[i + 1];
		}
	}

	return Environment.GetEnvironmentVariable("WEAVIE_SERVE_WORKSPACE") ?? string.Empty;
}
