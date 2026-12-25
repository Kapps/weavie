using Microsoft.AspNetCore.Http;
using Weavie.Hosting.Web;

namespace Weavie.Runner;

/// <summary>
/// Separates the runner's browser credential from the bearer its machine API takes. That API also takes the workers' own
/// token: a worker already is a shell as this user, and its page lists this machine's folders through it.
/// </summary>
internal sealed class RunnerAuthentication {
	private readonly PersistentTokenCookie _cookie;
	private readonly PersistentTokenCookie _worker;

	public RunnerAuthentication(string token, PersistentTokenCookie worker) {
		_cookie = new PersistentTokenCookie("weavie-runner", token);
		_worker = worker;
	}

	public bool BrowserMatches(HttpContext context) => _cookie.Matches(context);

	public bool BearerMatches(HttpContext context) {
		string header = context.Request.Headers.Authorization.ToString();
		if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) {
			return false;
		}

		string token = header["Bearer ".Length..].Trim();
		return _cookie.TokenMatches(token) || _worker.TokenMatches(token);
	}

	public async Task<bool> SignInAsync(HttpContext context) {
		if (!context.Request.HasFormContentType) {
			return false;
		}

		var form = await context.Request.ReadFormAsync(context.RequestAborted).ConfigureAwait(false);
		if (!_cookie.TokenMatches(form["token"].ToString())) {
			return false;
		}

		_cookie.Establish(context);
		return true;
	}
}
