using System.Net;
using Xunit;

namespace Weavie.Remote.Tests;

/// <summary>A browser visiting the runner at <paramref name="runner"/>, with its own cookies.</summary>
internal sealed class Browser(string runner) : IDisposable {
	/// <summary>Sends its requests, following no redirect.</summary>
	public HttpClient Http { get; } = new(new HttpClientHandler { AllowAutoRedirect = false, CookieContainer = new CookieContainer() }) {
		BaseAddress = new Uri(runner),
		Timeout = TimeSpan.FromSeconds(20),
	};

	/// <summary>Enters the runner's <paramref name="token"/>, which this browser then remembers for a year.</summary>
	public async Task SignInAsync(string token) {
		using var response = await Http.PostAsync("/", new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = token }));
		Assert.Equal(HttpStatusCode.OK, response.StatusCode);
		string cookie = Assert.Single(response.Headers.GetValues("Set-Cookie")).ToLowerInvariant();
		Assert.StartsWith("weavie-runner-", cookie, StringComparison.Ordinal);
		Assert.Contains("httponly", cookie, StringComparison.Ordinal);
		Assert.Contains("samesite=strict", cookie, StringComparison.Ordinal);
		Assert.Contains("max-age=31536000", cookie, StringComparison.Ordinal);
	}

	/// <summary>Opens <paramref name="path"/> and follows it to the app, sitting through the page shown while it starts.</summary>
	public async Task<(string Path, string Page)> OpenAsync(string path) {
		var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
		while (DateTime.UtcNow < deadline) {
			using var response = await Http.GetAsync(path);
			if (response.StatusCode == HttpStatusCode.Redirect) {
				path = response.Headers.Location!.OriginalString;
				continue;
			}

			Assert.Equal(HttpStatusCode.OK, response.StatusCode);
			string page = await response.Content.ReadAsStringAsync();
			if (path != "/") return (path, page);
			Assert.Contains("http-equiv=\"refresh\"", page, StringComparison.Ordinal);
			await Task.Delay(100);
		}

		throw new TimeoutException($"the runner never opened {path}");
	}

	public void Dispose() => Http.Dispose();
}
