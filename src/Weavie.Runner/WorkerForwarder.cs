using System.Net;
using Weavie.Hosting.Web;
using Yarp.ReverseProxy.Forwarder;

namespace Weavie.Runner;

/// <summary>
/// Serves each workspace's worker under a path of the runner's own address, so a machine is one origin however many
/// workspaces are open. Requests pass through as they are; the worker checks them.
/// </summary>
internal sealed class WorkerForwarder : HttpTransformer, IDisposable {
	public const string Prefix = "/w";

	private readonly RunnerWorkspaces _workspaces;
	private readonly IHttpForwarder _forwarder;
	private readonly PersistentTokenCookie _workerCookie;
	private readonly CancellationToken _stopping;
	private readonly HttpMessageInvoker _client = new(new SocketsHttpHandler {
		UseProxy = false,
		AllowAutoRedirect = false,
		AutomaticDecompression = DecompressionMethods.None,
		UseCookies = false,
	});

	/// <summary>Creates the forwarder, which ends the connections of open windows on <paramref name="stopping"/>.</summary>
	public WorkerForwarder(RunnerWorkspaces workspaces, IHttpForwarder forwarder, PersistentTokenCookie workerCookie, CancellationToken stopping) {
		_workspaces = workspaces;
		_forwarder = forwarder;
		_workerCookie = workerCookie;
		_stopping = stopping;
	}

	public async Task ServeAsync(HttpContext context, string id, string path) {
		// Only a signed-in request may start a workspace that isn't running yet; the home screen starts at the runner's own address.
		bool signedIn = _workerCookie.Matches(context);
		bool starts = signedIn || _workerCookie.TokenMatches(context.Request.Query["token"].ToString());
		var backend = (starts ? _workspaces.Find(id) : null) ?? _workspaces.Running(id);
		if (path is "" or "index.html") {
			// The front page signs in, waits for a starting worker, and picks another workspace for one that is gone.
			if (backend?.WorkspaceRoot is not null) LastWorkspace.Remember(context, id);
			if (backend is null || !signedIn || await _workspaces.StatusAsync(backend).ConfigureAwait(false) != "running") {
				context.Response.Headers.CacheControl = "no-store";
				context.Response.Redirect("/");
				return;
			}
		}
		if (backend is null) {
			context.Response.StatusCode = StatusCodes.Status404NotFound;
			return;
		}

		context.Request.PathBase = backend.Path.TrimEnd('/');
		context.Request.Path = $"/{path}";
		await _forwarder.SendAsync(
			context, $"http://{HeadlessLauncher.WorkerHost}:{backend.Port}/", _client, ForwarderRequestConfig.Empty, this, _stopping).ConfigureAwait(false);
	}

	public override async ValueTask TransformRequestAsync(HttpContext httpContext, HttpRequestMessage proxyRequest, string destinationPrefix, CancellationToken cancellationToken) {
		await base.TransformRequestAsync(httpContext, proxyRequest, destinationPrefix, cancellationToken).ConfigureAwait(false);
		// The worker compares a page's origin with the host it was asked for, which is the runner's.
		proxyRequest.Headers.Host = httpContext.Request.Host.Value;
	}

	public void Dispose() => _client.Dispose();
}
