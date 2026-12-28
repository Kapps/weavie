using Weavie.Core;
using Weavie.Core.Credentials;
using Weavie.Core.Remote;
using Weavie.Hosting.Machines;
using Weavie.Hosting.Web;
using Weavie.Runner;
using Yarp.ReverseProxy.Forwarder;

if (args.Contains("--help", StringComparer.Ordinal)) {
	Console.WriteLine(RunnerOptions.HelpText);
	return 0;
}

var credentials = new FileCredentialStore(WeaviePaths.CredentialsDir);
var (options, optionsError) = RunnerOptions.Resolve(args, credentials);
if (options is null) {
	Console.Error.WriteLine($"[weavie-runner] {optionsError}");
	return 1;
}

// A typo'd flag (e.g. --autoupdate for --auto-update) would otherwise be dropped in silence, disabling a
// feature the operator asked for. Warn, but keep running — an unknown arg isn't fatal.
foreach (string unknown in RunnerOptions.UnknownArgs(args)) {
	Console.WriteLine($"[weavie-runner] warning: unrecognized runner flag '{unknown}'");
}

// Print identity before anything that can block (the tailscale front shells out), so a stall is always visible.
Console.WriteLine($"[weavie-runner] tls: {options.Tls.ToString().ToLowerInvariant()}");
Console.Out.Flush();

// The TLS front owns where the runner binds and the address it is reached at. Tailscale mode sets up
// `tailscale serve` here, so creation can fail loudly (and exit) when the daemon can't be driven.
ITlsFront builtFront;
try {
	builtFront = TlsFronts.Create(options, new TailscaleCli(), line => Log($"[tls] {line}"));
} catch (InvalidOperationException ex) {
	Console.Error.WriteLine($"[weavie-runner] TLS setup failed: {ex.Message}");
	return 1;
}

await using var front = builtFront;

// Auto-update: workers spawn from the managed layout's resolved `current` version once one is staged;
// until then (and always, with the flag off) they spawn the co-located build the options resolved.
var versions = options.AutoUpdate ? VersionStore.Open(line => Log($"[update] {line}")) : null;
Func<string> workerPath = versions is { } store
	? () => store.ActiveWorkerPath() ?? options.HeadlessPath
	: () => options.HeadlessPath;

var builder = WebApplication.CreateSlimBuilder(args);
builder.Logging.ClearProviders();
builder.WebHost.UseUrls($"http://{front.BindAddress}:{options.Port}");
builder.Services.AddHttpForwarder();
builder.Services.ConfigureHttpJsonOptions(json => json.SerializerOptions.TypeInfoResolverChain.Insert(0, MachineJson.Default));
await using var app = builder.Build();

// Workers start once the runner listens, so its address already carries the port it actually bound.
var launcher = new HeadlessLauncher(workerPath, () => app.Urls.First(), entry =>
	Log($"[{entry.Name}] {entry.Level.ToString().ToLowerInvariant()}: {entry.Message}"));
await using var workspaces = new RunnerWorkspaces(
	WeaviePaths.RunnerWorkspacesFile, folder => new BackendManager(options, folder, launcher));

using var updater = versions is { } activeStore
	? new UpdatePoller(options, activeStore, workspaces, line => Log($"[update] {line}"))
	: null;
Func<UpdateStatus> updateStatus = updater is { } poller ? poller.Snapshot : UpdatePoller.Disabled;

var workerCookie = new PersistentTokenCookie("weavie", WorkerAccessToken.Derive(options.RunnerToken));
var authentication = new RunnerAuthentication(options.RunnerToken, workerCookie);
using var forwarder = new WorkerForwarder(workspaces, app.Services.GetRequiredService<IHttpForwarder>(), workerCookie, app.Lifetime.ApplicationStopping);
// Everything but the sign-in page and the workers, which check their own requests, needs the bearer token.
app.Use(async (context, next) => {
	if (BrowserEntry.Serves(context.Request.Path) || context.Request.Path.StartsWithSegments(WorkerForwarder.Prefix, StringComparison.Ordinal)
		|| authentication.BearerMatches(context)) {
		await next().ConfigureAwait(false);
		return;
	}

	context.Response.StatusCode = StatusCodes.Status401Unauthorized;
});
MachineRoutes.Map(app, workspaces);
new BrowserEntry(workspaces, authentication, workerCookie, updateStatus).Map(app, workerPath);
app.Map($"{WorkerForwarder.Prefix}/{{id}}/{{**path}}", (HttpContext context, string id, string? path) => forwarder.ServeAsync(context, id, path ?? string.Empty));

// Bind before reserving a worker's port: --port 0 asks the OS for one at bind, and a port already reserved for a
// worker is exactly what it could hand this listener instead, after which that worker can never have it.
await app.StartAsync().ConfigureAwait(false);

// Before any worker starts: a runner that died mid-update confirms the staged build, or rolls it back, on the workers
// it starts now.
if (updater is { } activePoller) {
	activePoller.Start();
} else {
	Log("[update] auto-update off — pass --auto-update [stable|latest] to enable (default: stable)");
}
workspaces.Restore();

Console.WriteLine($"[weavie-runner] worker headless: {options.HeadlessPath}");
Console.WriteLine($"[weavie-runner] workspaces: {(workspaces.Known is { Count: > 0 } known ? string.Join(", ", known) : "none opened yet")}");
Console.WriteLine($"[weavie-runner] address: {front.RegisterUrl(new Uri(app.Urls.First()).Port)}");
Console.WriteLine($"[weavie-runner] runner token: in {credentials.PathFor(RunnerOptions.RunnerCredential)}");
Console.Out.Flush();

await app.WaitForShutdownAsync().ConfigureAwait(false);
return 0;

static void Log(string line) {
	Console.WriteLine(line);
	Console.Out.Flush();
}
