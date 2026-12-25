using Weavie.Core.Workspaces;
using Weavie.Hosting.Web;

namespace Weavie.Runner;

/// <summary>
/// The runner's own address in a browser: signs in once for the whole machine, then reopens the workspace this browser
/// had open last, or the home screen when none has been opened.
/// </summary>
internal sealed class BrowserEntry(
	RunnerWorkspaces workspaces, RunnerAuthentication authentication, PersistentTokenCookie workerCookie, Func<UpdateStatus> updateStatus) {
	public static bool Serves(PathString path) => path == "/" || path == TokenConnectPage.IconPath || path == TokenConnectPage.ManifestPath;

	public void Map(WebApplication app, Func<string> workerPath) {
		app.MapMethods("/", [HttpMethods.Get, HttpMethods.Post], ServeAsync);

		// The sign-in page's icon and manifest are the worker's own, so a Home Screen install from the runner is the app.
		app.MapGet(TokenConnectPage.IconPath, () => WorkerAsset(TokenConnectPage.IconPath, "image/png"));
		app.MapGet(TokenConnectPage.ManifestPath, () => WorkerAsset(TokenConnectPage.ManifestPath, "application/manifest+json"));

		IResult WorkerAsset(string path, string contentType) {
			string file = Path.Combine(WorkspaceHttpServerOptions.HeadlessWebRoot(Path.GetDirectoryName(workerPath())!), path[1..]);
			return File.Exists(file) ? Results.File(file, contentType) : Results.NotFound();
		}
	}

	private async Task ServeAsync(HttpContext context) {
		if (HttpMethods.IsPost(context.Request.Method)) {
			if (await authentication.SignInAsync(context).ConfigureAwait(false)) {
				await RunnerStatusPage.WriteAcceptedAsync(context).ConfigureAwait(false);
			} else {
				await RunnerConnectPage.WriteAsync(context, invalidToken: true).ConfigureAwait(false);
			}
			return;
		}

		if (context.Request.QueryString.HasValue) {
			Redirect(context, "/");
			return;
		}

		if (!authentication.BrowserMatches(context)) {
			await RunnerConnectPage.WriteAsync(context, invalidToken: false).ConfigureAwait(false);
			return;
		}

		workerCookie.Establish(context);
		var backend = workspaces.Find(LastWorkspace.Read(context)) ?? workspaces.OpenMostRecent();
		string status = await workspaces.StatusAsync(backend).ConfigureAwait(false);
		var update = updateStatus();
		if (status == "failed") {
			var others = workspaces.Known
				.Where(folder => folder != backend.WorkspaceRoot)
				.Select(folder => (WorkspaceNaming.Label(folder), WorkspaceBackend.PathOf(folder)));
			await RunnerStatusPage.WriteFailedAsync(context, backend.Label, [.. others], update).ConfigureAwait(false);
		} else if (status != "running") {
			await RunnerStatusPage.WriteWaitingAsync(context, backend.Label, status, update).ConfigureAwait(false);
		} else if (UpdateRequiresAttention(update)) {
			await RunnerStatusPage.WriteAttentionAsync(context, backend.Label, backend.Path, update).ConfigureAwait(false);
		} else {
			Redirect(context, backend.Path);
		}
	}

	internal static bool UpdateRequiresAttention(UpdateStatus update) =>
		update.RunnerBehind
		|| update.Phase is "error" or "failed" or "rolled-back";

	private static void Redirect(HttpContext context, string path) {
		context.Response.Headers.CacheControl = "no-store";
		context.Response.Headers["Referrer-Policy"] = "no-referrer";
		context.Response.Redirect(path);
	}
}

/// <summary>The workspace a browser had open last, which the runner's address reopens.</summary>
internal static class LastWorkspace {
	private const string Cookie = "weavie-last-workspace";

	public static string? Read(HttpContext context) => context.Request.Cookies[Cookie];

	public static void Remember(HttpContext context, string id) => context.Response.Cookies.Append(Cookie, id, new CookieOptions {
		HttpOnly = true,
		IsEssential = true,
		MaxAge = TimeSpan.FromDays(365),
		SameSite = SameSiteMode.Strict,
	});
}
