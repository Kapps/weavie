using System.Net;
using Weavie.Hosting.Web;

namespace Weavie.Headless;

/// <summary>
/// The host's listening decision, resolved once from CLI/env and, for the token, standard input. Only
/// <see cref="Remote"/> binds the network and it mandates a token, so an exposed-but-unauthenticated host is
/// unrepresentable; auth keys off the mode.
/// </summary>
internal abstract record ListenMode {
	private ListenMode() {
	}

	/// <summary>Loopback only. The shared workspace server mints its authentication token at startup.</summary>
	internal sealed record Local : ListenMode;

	/// <summary>A network bind with a required token; auth is enforced for every request.</summary>
	internal sealed record Remote(string Bind, string Token) : ListenMode;

	/// <summary>The interface to bind for this mode (loopback unless remote).</summary>
	public string BindAddress => this is Remote remote ? remote.Bind : "127.0.0.1";

	/// <summary>
	/// Resolves the mode, or <c>(null, error)</c> for an unsafe combination so the caller fails closed —
	/// "exposed" always implies "authenticated." A remote host reads its token as the first line of
	/// <paramref name="input"/>: other accounts can read its arguments, and its children inherit its environment.
	/// </summary>
	public static (ListenMode? Mode, string? Error) Resolve(string[] args, TextReader input) {
		ArgumentNullException.ThrowIfNull(input);
		bool remote = HasFlag(args, "--remote")
			|| IsTruthy(Environment.GetEnvironmentVariable("WEAVIE_SERVE_REMOTE"));
		string? bind = Value(args, "--bind") ?? Environment.GetEnvironmentVariable("WEAVIE_SERVE_BIND");

		if (remote) {
			string? contractValue = Value(args, "--spawn-contract");
			if (!int.TryParse(contractValue, out int contract)) {
				return (null, "remote listening (--remote) requires --spawn-contract <generation>.");
			}

			if (contract != WorkspaceControlProtocol.SpawnContract) {
				return (null,
					$"runner spawn contract {contract} does not match worker contract "
					+ $"{WorkspaceControlProtocol.SpawnContract}; refusing to start.");
			}

			if (input.ReadLine() is not { Length: > 0 } token) {
				return (null, "remote listening (--remote) requires a token as the first line of standard input.");
			}

			return (new Remote(string.IsNullOrEmpty(bind) ? "0.0.0.0" : bind, token), null);
		}

		// Local mode refuses anything that would expose the host or imply auth.
		if (bind is not null && !IsLoopback(bind)) {
			return (null, $"--bind '{bind}' exposes a network interface and requires --remote (which mandates a token). Refusing.");
		}

		return (new Local(), null);
	}

	private static bool IsLoopback(string bind) =>
		bind is "127.0.0.1" or "::1" or "localhost"
		|| (IPAddress.TryParse(bind, out var ip) && IPAddress.IsLoopback(ip));

	private static bool HasFlag(string[] args, string name) => Array.IndexOf(args, name) >= 0;

	private static bool IsTruthy(string? value) => value is "1" or "true" or "TRUE" or "yes";

	private static string? Value(string[] args, string name) {
		for (int i = 0; i < args.Length - 1; i++) {
			if (args[i] == name) {
				return args[i + 1];
			}
		}

		return null;
	}
}
