namespace Weavie.Core.Git;

/// <summary>What a repo's <c>origin</c> says about which repo it is, whichever computer it was read on.</summary>
public static class RepoOrigin {
	/// <summary>Whether <paramref name="a"/> and <paramref name="b"/> name one repo, over any protocol; false when either is missing.</summary>
	public static bool Same(string? a, string? b) =>
		Identity(a) is { } identity && identity == Identity(b);

	/// <summary>The folder name <c>git clone</c> gives <paramref name="origin"/>.</summary>
	public static string FolderName(string origin) {
		string key = Key(origin) ?? throw new ArgumentException("The repo has no origin.", nameof(origin));
		return key[(key.LastIndexOfAny(['/', '\\']) + 1)..];
	}

	/// <summary><paramref name="origin"/> without a password or token written into it, for sending to another machine.</summary>
	public static string WithoutCredentials(string origin) {
		ArgumentNullException.ThrowIfNull(origin);
		var (scheme, authority, path) = Split(origin);
		return scheme.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? $"{scheme}://{Host(authority)}{path}" : origin;
	}

	/// <summary>What <see cref="Same"/> origins share and others don't, or null for none.</summary>
	internal static string? Identity(string? origin) => Key(origin)?.ToUpperInvariant();

	private static string? Key(string? origin) {
		if (string.IsNullOrWhiteSpace(origin)) return null;
		var (scheme, authority, path) = Split(origin.Trim());
		string trimmed = path.TrimEnd('/');
		if (trimmed.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) trimmed = trimmed[..^".git".Length];
		return scheme.Length == 0 && authority.Length == 0 ? trimmed : $"{HostName(authority)}/{trimmed.TrimStart('/')}";
	}

	// git's three spellings: scheme://authority/path, user@host:path, and a plain local path.
	private static (string Scheme, string Authority, string Path) Split(string origin) {
		int scheme = origin.IndexOf("://", StringComparison.Ordinal);
		if (scheme >= 0) {
			string rest = origin[(scheme + 3)..];
			int slash = rest.IndexOf('/', StringComparison.Ordinal);
			return slash < 0 ? (origin[..scheme], rest, string.Empty) : (origin[..scheme], rest[..slash], rest[slash..]);
		}

		int colon = origin.IndexOf(':', StringComparison.Ordinal);
		int separator = origin.IndexOfAny(['/', '\\']);
		// One letter before the colon is a Windows drive, not a host.
		return colon > 1 && (separator < 0 || colon < separator)
			? (string.Empty, origin[..colon], origin[(colon + 1)..])
			: (string.Empty, string.Empty, origin);
	}

	// One server answers https and ssh on different ports, so a port doesn't say which repo it is.
	private static string HostName(string authority) {
		string host = Host(authority);
		int port = host.LastIndexOf(':');
		return port > host.LastIndexOf(']') ? host[..port] : host;
	}

	private static string Host(string authority) => authority[(authority.LastIndexOf('@') + 1)..];
}
