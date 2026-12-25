using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Weavie.Core.Credentials;
using Xunit;

namespace Weavie.Remote.Tests;

/// <summary>Launches a real <c>Weavie.Runner</c>, with nothing opened on it yet, once for the suite.</summary>
public sealed class RunnerFixture : IAsyncLifetime {
	private readonly TempDirectory _root = new("weavie-runner-tests");

	public HostHandle Host { get; private set; } = null!;

	public async Task InitializeAsync() => Host = await StartRunnerAsync(_root.Path, Hosts.FreePort(), Tokens.Correct);

	/// <summary>Starts a runner that keeps its state, <paramref name="token"/> included, in <paramref name="root"/>.</summary>
	internal static Task<HostHandle> StartRunnerAsync(string root, int port, string token) {
		new FileCredentialStore(Path.Combine(root, "credentials")).Save("runner", new CredentialSecret(token));
		return HostHandle.StartAsync(
			Hosts.RunnerDll,
			["--port", port.ToString(), "--bind", "127.0.0.1", "--headless", Hosts.HeadlessDll],
			port,
			readyMarker: "[weavie-runner] address: http://",
			timeout: TimeSpan.FromSeconds(60),
			runnerRoot: root);
	}

	public async Task DisposeAsync() {
		await Host.DisposeAsync();
		_root.Dispose();
	}
}

/// <summary>
/// Black-box auth against the real runner: the browser root establishes persistent cookies and hands off to a
/// workspace, while the machine API remains explicit-Bearer-only and default-deny.
/// </summary>
public sealed class RunnerAuthTests(RunnerFixture fixture) : IClassFixture<RunnerFixture> {
	private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

	[Theory]
	[MemberData(nameof(Tokens.Denied), MemberType = typeof(Tokens))]
	public async Task Machine_api_is_denied_for_bad_query_token(string variant) {
		var response = await Http.GetAsync($"{fixture.Host.BaseUrl}/workspaces{Tokens.QuerySuffix(variant)}");
		Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
	}

	[Theory]
	[MemberData(nameof(Tokens.Denied), MemberType = typeof(Tokens))]
	public async Task Machine_api_is_denied_for_bad_bearer_token(string variant) {
		using var request = new HttpRequestMessage(HttpMethod.Get, $"{fixture.Host.BaseUrl}/workspaces");
		string? token = Tokens.Value(variant);
		if (token is not null) {
			// "Bearer " with an empty/short/wrong value must still be rejected.
			request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {token}");
		}

		var response = await Http.SendAsync(request);
		Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
	}

	[Fact]
	public async Task Machine_api_is_served_with_correct_bearer_token() {
		using var request = new HttpRequestMessage(HttpMethod.Get, $"{fixture.Host.BaseUrl}/workspaces");
		request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Tokens.Correct);
		var response = await Http.SendAsync(request);
		Assert.Equal(HttpStatusCode.OK, response.StatusCode);
		Assert.Equal("[]", await response.Content.ReadAsStringAsync());
	}

	[Fact]
	public async Task Machine_api_rejects_the_correct_token_in_the_query() {
		var response = await Http.GetAsync($"{fixture.Host.BaseUrl}/workspaces?token={Tokens.Correct}");
		Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
	}

	[Fact]
	public async Task Unknown_path_is_denied_by_default_without_a_token() {
		var response = await Http.GetAsync($"{fixture.Host.BaseUrl}/foo");
		Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
	}

	[Fact]
	public async Task Landing_page_shows_the_connect_form() {
		using var response = await Http.GetAsync($"{fixture.Host.BaseUrl}/");
		Assert.Equal(HttpStatusCode.OK, response.StatusCode);
		string page = await response.Content.ReadAsStringAsync();
		Assert.Contains("Runner token", page, StringComparison.Ordinal);
		Assert.Contains("~/.weavie/credentials/runner.key", page, StringComparison.Ordinal);
		Assert.False(response.Headers.TryGetValues("Set-Cookie", out _));
	}

	[Fact]
	public async Task Landing_page_installs_as_the_app_without_a_token() {
		using var page = await Http.GetAsync($"{fixture.Host.BaseUrl}/");
		string document = await page.Content.ReadAsStringAsync();
		Assert.Contains("<link rel=\"apple-touch-icon\" href=\"/weavie.png\">", document);
		Assert.Contains("<link rel=\"manifest\" href=\"/manifest.webmanifest\"", document);

		// The web app is built separately from the hosts, so the worker under test may ship neither file.
		foreach (var (file, type) in new[] { ("weavie.png", "image/png"), ("manifest.webmanifest", "application/manifest+json") }) {
			bool built = File.Exists(Path.Combine(Path.GetDirectoryName(Hosts.HeadlessDll)!, "wwwroot", file));
			using var asset = await Http.GetAsync($"{fixture.Host.BaseUrl}/{file}");
			Assert.Equal(built ? HttpStatusCode.OK : HttpStatusCode.NotFound, asset.StatusCode);
			if (built) {
				Assert.Equal(type, asset.Content.Headers.ContentType?.MediaType);
			}
		}
	}

	[Fact]
	public async Task Landing_page_scrubs_query_tokens_from_the_browser_url() {
		using var handler = new HttpClientHandler { AllowAutoRedirect = false };
		using var client = new HttpClient(handler);
		using var response = await client.GetAsync($"{fixture.Host.BaseUrl}/?token={Tokens.Correct}");
		Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
		Assert.Equal("/", response.Headers.Location?.OriginalString);
		Assert.False(response.Headers.TryGetValues("Set-Cookie", out _));
	}

	[Theory]
	[MemberData(nameof(Tokens.Denied), MemberType = typeof(Tokens))]
	public async Task Wrong_connect_token_is_rejected(string variant) {
		using var handler = new HttpClientHandler { AllowAutoRedirect = false };
		using var client = new HttpClient(handler);
		string token = Tokens.Value(variant) ?? string.Empty;
		using var response = await client.PostAsync(
			$"{fixture.Host.BaseUrl}/",
			new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = token }));
		Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
		Assert.Contains("That token was not accepted", await response.Content.ReadAsStringAsync());
		Assert.False(response.Headers.TryGetValues("Set-Cookie", out _));
	}

	[Fact]
	public async Task Signing_in_once_opens_the_home_screen_when_nothing_was_opened() {
		using var browser = new Browser(fixture.Host.BaseUrl);
		await browser.SignInAsync(Tokens.Correct);

		var home = await browser.OpenAsync("/");

		Assert.Equal("/w/home/", home.Path);
		Assert.DoesNotContain("Workspace token", home.Page, StringComparison.Ordinal);
	}

	[Theory]
	[InlineData("/w/home/")]
	[InlineData("/w/0123456789abcdef/")]
	public async Task A_workspace_sends_a_browser_that_never_signed_in_to_the_sign_in_page(string path) {
		using var browser = new Browser(fixture.Host.BaseUrl);

		using var response = await browser.Http.GetAsync(path);

		Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
		Assert.Equal("/", response.Headers.Location?.OriginalString);
	}

	[Fact]
	public async Task Browser_cookie_does_not_authorize_the_machine_api() {
		var cookies = new CookieContainer();
		using var handler = new HttpClientHandler { AllowAutoRedirect = false, CookieContainer = cookies };
		using var client = new HttpClient(handler);
		using var connect = await client.PostAsync(
			$"{fixture.Host.BaseUrl}/",
			new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = Tokens.Correct }));
		Assert.Equal(HttpStatusCode.OK, connect.StatusCode);

		using var response = await client.GetAsync($"{fixture.Host.BaseUrl}/workspaces");
		Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
	}

	[Fact]
	public async Task Https_forward_sets_a_secure_runner_cookie() {
		using var handler = new HttpClientHandler { AllowAutoRedirect = false };
		using var client = new HttpClient(handler);
		using var request = new HttpRequestMessage(HttpMethod.Post, $"{fixture.Host.BaseUrl}/") {
			Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = Tokens.Correct }),
		};
		request.Headers.TryAddWithoutValidation("X-Forwarded-Proto", "https");
		using var response = await client.SendAsync(request);
		Assert.Equal(HttpStatusCode.OK, response.StatusCode);
		Assert.Contains(
			response.Headers.GetValues("Set-Cookie"),
			value => value.Contains("Secure", StringComparison.OrdinalIgnoreCase));
	}
}
