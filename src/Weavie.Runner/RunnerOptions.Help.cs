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
		  --token <token>               Bearer token (default: generated)
		  --auto-update [stable|latest]  Enable worker updates (default channel: stable)
		  --manual-restart               Download updates, but apply one only when you press Restart Now
		  --github-token <token>        GitHub token for update downloads
		  --help                        Show this help
		""";
}
