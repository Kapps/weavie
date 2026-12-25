using System.Net;
using System.Security.Cryptography;
using Weavie.Core.Credentials;

namespace Weavie.Runner;

/// <summary>How the runner exposes its endpoints over TLS. See docs/specs/tls-on-the-runner.md.</summary>
public enum TlsMode {
	/// <summary>Loopback <c>http</c> only (local / headless use); a network bind is refused (fail closed).</summary>
	None,

	/// <summary>
	/// <c>https</c> URLs pointing at an operator-run TLS terminator (Caddy / nginx / a cloud LB) in front of the
	/// loopback ports. Requires <c>--public-host</c>.
	/// </summary>
	Proxy,

	/// <summary>Turnkey: the runner runs <c>tailscale serve</c> to front the loopback ports with the node's trusted cert.</summary>
	Tailscale,
}

/// <summary>
/// Resolved configuration for the runner daemon (CLI args, then environment, then defaults). Its secrets come only
/// from the credential store: every account on the machine can read a process's arguments, and its children inherit
/// its environment.
/// </summary>
public sealed partial record RunnerOptions {
	/// <summary>The credential id of <see cref="RunnerToken"/>.</summary>
	internal const string RunnerCredential = "runner";

	/// <summary>The credential id of <see cref="GitHubToken"/>.</summary>
	internal const string GitHubCredential = "runner-github";

	/// <summary>Path to the Weavie.Headless executable or <c>.dll</c> the workers run.</summary>
	public required string HeadlessPath { get; init; }

	/// <summary>Interface the runner binds. Secured modes front loopback, so this stays loopback there.</summary>
	public string Bind { get; init; } = "127.0.0.1";

	/// <summary>The runner's port (the loopback port a TLS front maps in secured modes).</summary>
	public int Port { get; init; } = 8800;

	/// <summary>How the runner is exposed over TLS.</summary>
	public TlsMode Tls { get; init; } = TlsMode.None;

	/// <summary>The public hostname a TLS terminator serves (required for <see cref="TlsMode.Proxy"/>).</summary>
	public string? PublicHost { get; init; }

	/// <summary>The public https port the runner is fronted on.</summary>
	public int HttpsPort { get; init; } = 443;

	/// <summary>The bearer token a client must present to drive the control plane.</summary>
	public required string RunnerToken { get; init; }

	/// <summary>The update channel; omitted <c>--auto-update</c> disables updates.</summary>
	public UpdateChannel UpdateChannel { get; init; }

	/// <summary>Whether the runner polls for worker updates.</summary>
	public bool AutoUpdate => UpdateChannel != UpdateChannel.Off;

	/// <summary>Whether a downloaded update waits for the user's Restart Now (<c>--manual-restart</c>).</summary>
	public bool ManualRestart { get; init; }

	/// <summary>GitHub token for the update poll/download; public repos work anonymously.</summary>
	public string? GitHubToken { get; init; }

	/// <summary>
	/// Builds the options from args + environment + <paramref name="credentials"/>, saving a new token there when it
	/// has none. Returns <c>(null, error)</c> when the worker binary can't be located or an unsafe combination is
	/// requested, so the runner fails loudly at startup instead of exposing an unencrypted endpoint or crash-looping
	/// a dead path.
	/// </summary>
	public static (RunnerOptions? Options, string? Error) Resolve(string[] args, FileCredentialStore credentials) {
		ArgumentNullException.ThrowIfNull(credentials);
		foreach (var (id, flag, variable) in new[] {
			(RunnerCredential, "--token", "WEAVIE_RUNNER_TOKEN"),
			(GitHubCredential, "--github-token", "WEAVIE_RUNNER_GITHUB_TOKEN"),
		}) {
			if (args.Any(arg => arg == flag || arg.StartsWith(flag + "=", StringComparison.Ordinal))) {
				return (null, $"{flag} shows its value to every account on this machine. Put it in {credentials.PathFor(id)} and start again without {flag}.");
			}
			if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable(variable))) {
				return (null, $"{variable} passes its value on to every agent and shell. Put it in {credentials.PathFor(id)} and start again without {variable}.");
			}
		}

		var (headlessPath, headlessError) = ResolveHeadlessPath(
			Arg(args, "--headless") ?? Environment.GetEnvironmentVariable("WEAVIE_HEADLESS_PATH"),
			AppContext.BaseDirectory);
		if (headlessPath is null) {
			return (null, headlessError);
		}

		var (tls, tlsError) = ResolveTls(args);
		if (tlsError is not null) {
			return (null, tlsError);
		}

		string bind = Arg(args, "--bind") ?? Environment.GetEnvironmentVariable("WEAVIE_RUNNER_BIND") ?? "127.0.0.1";
		int port = ParseInt(Arg(args, "--port") ?? Environment.GetEnvironmentVariable("WEAVIE_RUNNER_PORT"), 8800);
		string? publicHost = Arg(args, "--public-host") ?? Environment.GetEnvironmentVariable("WEAVIE_RUNNER_PUBLIC_HOST");
		publicHost = string.IsNullOrEmpty(publicHost) ? null : publicHost;

		// A typo'd port must fail loudly, not silently fall back to the default the operator never sees.
		var (httpsPort, httpsPortError) = ParsePort(args, "--https-port");
		if (httpsPortError is not null) {
			return (null, httpsPortError);
		}

		// Fail closed: an exposed endpoint must terminate TLS.
		if (tls == TlsMode.None && !IsLoopback(bind)) {
			return (null, $"--bind '{bind}' exposes the runner without TLS. Use --tls tailscale (turnkey) or --tls proxy, or bind loopback. Refusing.");
		}

		if (tls == TlsMode.Proxy && publicHost is null) {
			return (null, "--tls proxy requires --public-host <host> (the hostname your TLS terminator serves).");
		}

		// The TLS fronts map the public port against the runner's before Kestrel binds, so an OS-assigned
		// port can't reach them.
		if (port == 0 && tls != TlsMode.None) {
			return (null, "--port 0 (OS-assigned) needs a TLS-less runner — the TLS fronts map a fixed port.");
		}

		var (updateChannel, updateError) = ResolveUpdateChannel(args);
		if (updateError is not null) {
			return (null, updateError);
		}
		bool manualRestart = args.Contains("--manual-restart");
		if (manualRestart && updateChannel == UpdateChannel.Off) {
			return (null, "--manual-restart needs --auto-update: it holds a downloaded update until you restart.");
		}

		CredentialSecret? runnerToken, gitHubToken;
		try {
			gitHubToken = credentials.Read(GitHubCredential);
			runnerToken = credentials.Read(RunnerCredential);
			if (runnerToken is null) {
				runnerToken = new CredentialSecret(NewToken());
				credentials.Save(RunnerCredential, runnerToken);
			}
		} catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException) {
			return (null, ex.Message);
		}

		return (new RunnerOptions {
			HeadlessPath = headlessPath,
			Bind = bind,
			Port = port,
			Tls = tls,
			PublicHost = publicHost,
			HttpsPort = httpsPort ?? 443,
			RunnerToken = runnerToken.Reveal(),
			UpdateChannel = updateChannel,
			ManualRestart = manualRestart,
			GitHubToken = gitHubToken?.Reveal(),
		}, null);
	}

	// Every flag Resolve reads. An arg outside this set is a typo we warn about (not reject) — the runner
	// still starts, but the operator sees that e.g. --autoupdate never enabled --auto-update.
	private static readonly HashSet<string> KnownFlags = new(StringComparer.Ordinal) {
		"--headless", "--tls", "--bind", "--port", "--public-host", "--https-port", "--auto-update",
		"--manual-restart",
	};

	/// <summary>The <c>--</c>-prefixed args <see cref="Resolve"/> doesn't recognize, in argv order (for a startup warning).</summary>
	public static IReadOnlyList<string> UnknownArgs(string[] args) {
		ArgumentNullException.ThrowIfNull(args);
		return [.. args.Where(a => a.StartsWith("--", StringComparison.Ordinal) && !KnownFlags.Contains(a))];
	}

	/// <summary>A URL-safe random token (128 bits of entropy, lowercase hex).</summary>
	private static string NewToken() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

	private static (TlsMode Mode, string? Error) ResolveTls(string[] args) {
		string? value = Arg(args, "--tls") ?? Environment.GetEnvironmentVariable("WEAVIE_RUNNER_TLS");
		if (string.IsNullOrEmpty(value)) {
			return (TlsMode.None, null);
		}

		return value.ToLowerInvariant() switch {
			"none" => (TlsMode.None, null),
			"proxy" => (TlsMode.Proxy, null),
			"tailscale" => (TlsMode.Tailscale, null),
			_ => (TlsMode.None, $"--tls '{value}' is not a known mode (use none, proxy, or tailscale)."),
		};
	}

	private static bool IsLoopback(string bind) =>
		bind is "127.0.0.1" or "::1" or "localhost"
		|| (IPAddress.TryParse(bind, out var ip) && IPAddress.IsLoopback(ip));

	private static int ParseInt(string? value, int fallback) => int.TryParse(value, out int parsed) ? parsed : fallback;

	// An explicitly-provided numeric option: absent → (null, null); valid → (value, null); present-but-unparseable
	// → (null, error), so a typo fails loudly instead of silently using the default.
	private static (int? Value, string? Error) ParsePort(string[] args, string name) {
		string? raw = Arg(args, name);
		if (raw is null) {
			return (null, null);
		}

		return int.TryParse(raw, out int parsed) ? (parsed, null) : (null, $"{name} '{raw}' is not a valid port number.");
	}

	private static string? Arg(string[] args, string name) {
		for (int i = 0; i < args.Length - 1; i++) {
			if (args[i] == name) {
				return args[i + 1];
			}
		}

		return null;
	}

	/// <summary>
	/// Resolves the worker binary, or <c>(null, error)</c> when it can't be found — never an unconfirmed path.
	/// An explicit <c>--headless</c> / <c>WEAVIE_HEADLESS_PATH</c> must point at a real file; otherwise probes
	/// the known build locations, erroring with every path checked on failure.
	/// </summary>
	internal static (string? Path, string? Error) ResolveHeadlessPath(string? explicitPath, string baseDir) {
		if (!string.IsNullOrEmpty(explicitPath)) {
			string full = Path.GetFullPath(explicitPath);
			return File.Exists(full)
				? (full, null)
				: (null, $"--headless '{explicitPath}' does not exist (resolved to '{full}').");
		}

		var candidates = ProbeCandidates(baseDir);
		foreach (string candidate in candidates) {
			if (File.Exists(candidate)) {
				return (candidate, null);
			}
		}

		return (null,
			"could not locate the Weavie.Headless worker binary. Checked:\n  " + string.Join("\n  ", candidates)
			+ "\nBuild Weavie.Headless in the same configuration as the runner, or pass --headless <path> (Weavie.Headless, Weavie.Headless.exe, or Weavie.Headless.dll).");
	}

	/// <summary>
	/// Build locations to probe for the worker, nearest-first: dev sibling output, the published
	/// <c>worker/</c> subfolder, then a same-dir co-locate. Only the last <c>Weavie.Runner</c> path segment is
	/// rewritten, so a checkout under a <c>Weavie.Runner</c> directory can't be corrupted.
	/// </summary>
	private static IReadOnlyList<string> ProbeCandidates(string baseDir) {
		string sibling = ReplaceLast(
			baseDir,
			$"{Path.DirectorySeparatorChar}Weavie.Runner{Path.DirectorySeparatorChar}",
			$"{Path.DirectorySeparatorChar}Weavie.Headless{Path.DirectorySeparatorChar}");

		var bundled = HeadlessBinary.BundleCandidates(baseDir);
		return sibling == baseDir
			? [.. bundled]
			: [.. HeadlessBinary.InDirectory(sibling).Concat(bundled).Distinct(StringComparer.Ordinal)];
	}

	/// <summary>Replaces the LAST occurrence of <paramref name="find"/> only (or returns the string unchanged).</summary>
	private static string ReplaceLast(string value, string find, string replacement) {
		int index = value.LastIndexOf(find, StringComparison.Ordinal);
		return index < 0
			? value
			: string.Concat(value.AsSpan(0, index), replacement, value.AsSpan(index + find.Length));
	}
}
