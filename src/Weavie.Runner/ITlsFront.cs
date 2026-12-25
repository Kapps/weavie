namespace Weavie.Runner;

/// <summary>
/// Decides how the runner is reached over TLS. An implementation owns the address the runner listens on, names the
/// URL it is reached at, and — for an active terminator like <c>tailscale serve</c> — sets up and tears the
/// termination down. See docs/specs/tls-on-the-runner.md.
/// </summary>
internal interface ITlsFront : IAsyncDisposable {
	/// <summary>The interface the runner's Kestrel server binds.</summary>
	string BindAddress { get; }

	/// <summary>
	/// The URL an operator adds as the remote machine and opens on a phone (shown at startup), given the
	/// <paramref name="controlPort"/> Kestrel actually bound (meaningful when launched with --port 0).
	/// </summary>
	string RegisterUrl(int controlPort);
}
