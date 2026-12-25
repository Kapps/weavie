using Weavie.Core.Remote;
using Xunit;

namespace Weavie.Runner.Tests;

/// <summary>
/// Covers the <see cref="ITlsFront"/> implementations: <see cref="StaticFront"/>'s URL building for the local
/// and proxy modes, and <see cref="TailscaleServeFront"/>'s serve setup, advertised MagicDNS URL, teardown, and
/// loud failures — all driven by a fake <see cref="ITailscaleCli"/>, so no real daemon is touched.
/// </summary>
public sealed class TlsFrontTests {
	private static RunnerOptions Options(TlsMode mode) => new() {
		HeadlessPath = "/headless.dll",
		RunnerToken = "rtok",
		Tls = mode,
	};

	[Fact]
	public void Static_none_names_the_loopback_address() {
		var front = new StaticFront(Options(TlsMode.None));
		Assert.Equal("127.0.0.1", front.BindAddress);
		Assert.Equal("http://127.0.0.1:5555", front.RegisterUrl(5555));
	}

	[Fact]
	public void Static_proxy_names_the_public_https_address() {
		var front = new StaticFront(Options(TlsMode.Proxy) with { PublicHost = "weavie.example.com", HttpsPort = 8443 });
		Assert.Equal("127.0.0.1", front.BindAddress);
		Assert.Equal("https://weavie.example.com:8443", front.RegisterUrl(7000));
	}

	[Fact]
	public void Tailscale_maps_one_port_and_advertises_magicdns() {
		var cli = new FakeTailscaleCli();
		var front = new TailscaleServeFront(Options(TlsMode.Tailscale) with { Port = 8800 }, cli, log: null);

		Assert.Equal(["serve", "--bg", "--https=443", "http://127.0.0.1:8800"], Assert.Single(cli.Calls, c => c[0] == "serve"));
		Assert.Equal("https://box.tnet.ts.net", front.RegisterUrl(8800)); // 443 omitted
	}

	[Fact]
	public async Task Tailscale_clears_its_mapping_on_dispose() {
		var cli = new FakeTailscaleCli();
		var front = new TailscaleServeFront(Options(TlsMode.Tailscale), cli, log: null);
		await front.DisposeAsync();
		Assert.Contains(cli.Calls, c => c.SequenceEqual(["serve", "--https=443", "off"]));
	}

	[Fact]
	public void Tailscale_fails_loud_when_logged_out() {
		var cli = new FakeTailscaleCli { StatusResult = new TailscaleResult(0, "{\"Self\":{}}", "") };
		var ex = Assert.Throws<InvalidOperationException>(
			() => new TailscaleServeFront(Options(TlsMode.Tailscale), cli, log: null));
		Assert.Contains("MagicDNS", ex.Message);
	}

	[Fact]
	public void Tailscale_fails_loud_when_serve_fails() {
		var cli = new FakeTailscaleCli { ServeResult = new TailscaleResult(1, "", "HTTPS not enabled for this tailnet") };
		var ex = Assert.Throws<InvalidOperationException>(
			() => new TailscaleServeFront(Options(TlsMode.Tailscale), cli, log: null));
		Assert.Contains("serve", ex.Message);
	}

	private sealed class FakeTailscaleCli : ITailscaleCli {
		public string Executable => "tailscale";

		public IReadOnlyDictionary<string, string> ProcessEnvironment { get; } = new Dictionary<string, string>();

		public List<string[]> Calls { get; } = [];

		public TailscaleResult StatusResult { get; set; } = new(0, "{\"Self\":{\"DNSName\":\"box.tnet.ts.net.\"}}", "");

		public TailscaleResult ServeResult { get; set; } = new(0, "", "");

		public TailscaleResult Run(IReadOnlyList<string> args) {
			Calls.Add([.. args]);
			return args[0] == "status" ? StatusResult : ServeResult;
		}
	}
}
