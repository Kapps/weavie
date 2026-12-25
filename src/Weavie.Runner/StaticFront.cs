namespace Weavie.Runner;

/// <summary>
/// A front that performs no TLS work itself: it only chooses the bind address and names the runner's URL. Covers
/// <see cref="TlsMode.None"/> (loopback <c>http</c>, for local/headless use) and <see cref="TlsMode.Proxy"/> (an
/// <c>https</c> URL pointing at an operator-run TLS terminator). See <see cref="ITlsFront"/>.
/// </summary>
internal sealed class StaticFront : ITlsFront {
	private readonly RunnerOptions _options;

	/// <summary>Creates the front for <paramref name="options"/> (<see cref="TlsMode.None"/> or <see cref="TlsMode.Proxy"/>).</summary>
	public StaticFront(RunnerOptions options) {
		ArgumentNullException.ThrowIfNull(options);
		_options = options;
	}

	private bool Secure => _options.Tls == TlsMode.Proxy;

	/// <inheritdoc/>
	public string BindAddress => Secure ? "127.0.0.1" : _options.Bind;

	/// <inheritdoc/>
	public string RegisterUrl(int controlPort) => Secure
		? $"https://{TlsUrls.HostPort(_options.PublicHost!, _options.HttpsPort)}"
		: $"http://{_options.Bind}:{controlPort}";

	/// <inheritdoc/>
	public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
