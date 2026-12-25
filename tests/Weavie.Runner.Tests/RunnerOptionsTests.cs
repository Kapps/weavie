using Weavie.Core.Credentials;
using Xunit;

namespace Weavie.Runner.Tests;

/// <summary>
/// Covers <see cref="RunnerOptions.Resolve"/>: the <c>--tls</c> modes, the fail-closed rejection of an exposed
/// bind without TLS, and where the secrets come from — plus <see cref="RunnerOptions.UnknownArgs"/>.
/// </summary>
public sealed class RunnerOptionsTests : IDisposable {
	private readonly TempDirectory _dir = new("weavie-runner-options");

	public void Dispose() => _dir.Dispose();

	private FileCredentialStore Credentials => new(_dir.Combine("credentials"));

	private (RunnerOptions? Options, string? Error) Resolve(string[] args) => RunnerOptions.Resolve(args, Credentials);

	private string[] Args(params string[] extra) =>
		["--headless", _dir.WriteFile("Weavie.Headless", ""), .. extra];

	[Fact]
	public void Defaults_to_none_on_loopback() {
		var (options, error) = Resolve(Args());
		Assert.Null(error);
		Assert.NotNull(options);
		Assert.Equal(TlsMode.None, options.Tls);
		Assert.Equal("127.0.0.1", options.Bind);
	}

	[Fact]
	public void None_with_exposed_bind_fails_closed() {
		var (options, error) = Resolve(Args("--bind", "0.0.0.0"));
		Assert.Null(options);
		Assert.NotNull(error);
		Assert.Contains("without TLS", error);
	}

	[Fact]
	public void Proxy_requires_public_host() {
		var (options, error) = Resolve(Args("--tls", "proxy"));
		Assert.Null(options);
		Assert.NotNull(error);
		Assert.Contains("--public-host", error);
	}

	[Fact]
	public void Proxy_with_public_host_is_accepted() {
		var (options, error) = Resolve(Args("--tls", "proxy", "--public-host", "weavie.example.com"));
		Assert.Null(error);
		Assert.NotNull(options);
		Assert.Equal(TlsMode.Proxy, options.Tls);
		Assert.Equal("weavie.example.com", options.PublicHost);
	}

	// A runner serves every workspace, so the flag that tied it to one is reported rather than obeyed.
	[Fact]
	public void Workspace_flag_is_unknown() =>
		Assert.Equal(new[] { "--workspace" }, RunnerOptions.UnknownArgs(Args("--workspace", "/repo")));

	[Fact]
	public void Unknown_tls_mode_is_rejected() {
		var (options, error) = Resolve(Args("--tls", "wireguard"));
		Assert.Null(options);
		Assert.NotNull(error);
		Assert.Contains("not a known mode", error);
	}

	[Fact]
	public void Unparseable_explicit_port_is_rejected() {
		var (options, error) = Resolve(Args("--https-port", "not-a-number"));
		Assert.Null(options);
		Assert.NotNull(error);
		Assert.Contains("not a valid port", error);
	}

	[Fact]
	public void Recognized_args_report_no_unknowns() =>
		Assert.Empty(RunnerOptions.UnknownArgs(Args("--tls", "tailscale", "--auto-update")));

	// --autoupdate (one word) is not --auto-update; it must surface, not be silently dropped.
	[Fact]
	public void Misspelled_flag_surfaces_as_unknown() =>
		Assert.Equal(new[] { "--autoupdate" }, RunnerOptions.UnknownArgs(Args("--autoupdate")));

	[Theory]
	[InlineData(new string[] { }, UpdateChannel.Off)]
	[InlineData(new[] { "--auto-update" }, UpdateChannel.Stable)]
	[InlineData(new[] { "--auto-update", "--port", "8801" }, UpdateChannel.Stable)]
	[InlineData(new[] { "--auto-update", "stable" }, UpdateChannel.Stable)]
	[InlineData(new[] { "--auto-update", "latest" }, UpdateChannel.Latest)]
	public void AutoUpdateSelectsTheRequestedChannel(string[] args, UpdateChannel channel) {
		var (options, error) = Resolve(Args(args));
		Assert.Null(error);
		Assert.NotNull(options);
		Assert.Equal(channel, options.UpdateChannel);
		Assert.Equal(channel != UpdateChannel.Off, options.AutoUpdate);
	}

	[Fact]
	public void ManualRestartNeedsAutoUpdate() {
		Assert.True(Resolve(Args("--auto-update", "--manual-restart")).Options!.ManualRestart);
		Assert.False(Resolve(Args("--auto-update")).Options!.ManualRestart);
		Assert.Contains("--auto-update", Resolve(Args("--manual-restart")).Error);
	}

	[Theory]
	[InlineData("nightly")]
	[InlineData("")]
	public void InvalidUpdateChannelFailsAtStartup(string channel) {
		var (options, error) = Resolve(Args("--auto-update", channel));
		Assert.Null(options);
		Assert.Contains("--auto-update", error);
	}

	[Fact]
	public void DuplicateUpdateChannelFailsAtStartup() {
		var (options, error) = Resolve(Args("--auto-update", "stable", "--auto-update", "latest"));
		Assert.Null(options);
		Assert.Contains("--auto-update", error);
	}

	[Fact]
	public void The_first_start_creates_the_token_every_later_start_uses() {
		string? token = Resolve(Args()).Options?.RunnerToken;

		Assert.Equal(32, token?.Length);
		Assert.Equal(token, Resolve(Args()).Options?.RunnerToken);
	}

	[Fact]
	public void Secrets_come_from_the_credential_store() {
		Credentials.Save("runner", new CredentialSecret("kept"));
		Credentials.Save("runner-github", new CredentialSecret("ghp_x"));

		var (options, error) = Resolve(Args());

		Assert.Null(error);
		Assert.Equal(("kept", "ghp_x"), (options?.RunnerToken, options?.GitHubToken));
	}

	[Theory]
	[InlineData("runner.key", "--token", "secret")]
	[InlineData("runner.key", "--token=secret")]
	[InlineData("runner-github.key", "--github-token", "secret")]
	public void A_secret_on_the_command_line_stops_the_start(string file, params string[] args) {
		var (options, error) = Resolve(Args(args));

		Assert.Null(options);
		Assert.Contains(_dir.Combine("credentials", file), error);
		Assert.DoesNotContain("secret", error);
	}

	[Theory]
	[InlineData("runner.key", "WEAVIE_RUNNER_TOKEN")]
	[InlineData("runner-github.key", "WEAVIE_RUNNER_GITHUB_TOKEN")]
	public void A_secret_in_the_environment_stops_the_start(string file, string variable) {
		Environment.SetEnvironmentVariable(variable, "secret");
		try {
			var (options, error) = Resolve(Args());

			Assert.Null(options);
			Assert.Contains(_dir.Combine("credentials", file), error);
			Assert.DoesNotContain("secret", error);
		} finally {
			Environment.SetEnvironmentVariable(variable, null);
		}
	}

	[Fact]
	public void An_empty_token_file_stops_the_start() {
		_dir.CreateDirectory("credentials");
		_dir.WriteFile(Path.Combine("credentials", "runner.key"), "");

		var (options, error) = Resolve(Args());

		Assert.Null(options);
		Assert.Contains("is empty", error);
	}
}
