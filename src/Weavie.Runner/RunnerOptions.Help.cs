namespace Weavie.Runner;

public sealed partial record RunnerOptions {
	internal const string HelpText = """
		Usage: Weavie.Runner [options]

		  --headless <path>              Worker executable (Weavie.Headless / Weavie.Headless.exe)
		                                 or framework-dependent Weavie.Headless.dll, run through dotnet.
		                                 Overrides WEAVIE_HEADLESS_PATH; otherwise discovers the worker.
		  --bind <address>               Bind address (default: 127.0.0.1)
		  --port <port>                  Port (default: 8800; 0 allocates a port)
		  --tls <none|proxy|tailscale>    TLS mode (default: none, loopback only)
		  --public-host <host>           Public hostname (required for proxy TLS)
		  --https-port <port>            Public HTTPS port (default: 443)
		  --auto-update [stable|latest]  Enable worker updates (default channel: stable)
		  --manual-restart               Download updates, but apply one only when you press Restart Now
		  --help                        Show this help

		The token devices sign in with is in ~/.weavie/credentials/runner.key, created on the first start.
		A GitHub token for update downloads, which only a private repository needs, goes in runner-github.key beside it.
		""";
}
