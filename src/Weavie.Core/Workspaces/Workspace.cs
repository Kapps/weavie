using Weavie.Core.Git;

namespace Weavie.Core.Workspaces;

/// <summary>What a window is opened on. Its sessions are the only ones the window shows.</summary>
public abstract record Workspace {
	private const string RemoteScheme = "weavie-remote://";

	private Workspace() { }

	/// <summary>The home screen, where nothing is opened yet.</summary>
	public static Workspace None { get; } = new Nothing();

	/// <summary>Its identity on this computer: what its state on disk is filed under, and what finds its open window.</summary>
	public abstract WorkspaceId Id { get; }

	/// <summary>Its folder's leaf name.</summary>
	public abstract string Label { get; }

	/// <summary>The text that names it in the recents file and to a page; <see cref="Parse"/> reads it back.</summary>
	public abstract string Key { get; }

	/// <summary>Reads a <see cref="Key"/>: a folder on this computer, or one on another machine.</summary>
	public static Workspace Parse(string key) {
		ArgumentException.ThrowIfNullOrWhiteSpace(key);
		if (!key.StartsWith(RemoteScheme, StringComparison.Ordinal)) return new Local(key);
		return key[RemoteScheme.Length..].Split('/').Select(Uri.UnescapeDataString).ToArray() is [{ Length: > 0 } machine, { Length: > 0 } folder, var origin]
			? new Remote(machine, folder, origin.Length == 0 ? null : origin)
			: throw new FormatException($"'{key}' isn't a workspace.");
	}

	/// <summary>A folder on this computer.</summary>
	public sealed record Local : Workspace {
		/// <summary>Names <paramref name="folder"/>, made absolute.</summary>
		public Local(string folder) {
			ArgumentException.ThrowIfNullOrEmpty(folder);
			Folder = Path.GetFullPath(folder);
		}

		/// <summary>Its absolute path.</summary>
		public string Folder { get; }

		/// <inheritdoc/>
		public override WorkspaceId Id => WorkspaceId.ForPath(Folder);

		/// <inheritdoc/>
		public override string Label => WorkspaceNaming.Label(Folder);

		/// <inheritdoc/>
		public override string Key => Folder;
	}

	/// <summary>A folder on another machine, with no copy on this computer.</summary>
	/// <param name="Machine">The name the machine was added under.</param>
	/// <param name="Folder">The folder's path on that machine.</param>
	/// <param name="Origin">Its git <c>origin</c>, which finds the same repo on other machines; null when it has none.</param>
	public sealed record Remote(string Machine, string Folder, string? Origin) : Workspace {
		/// <inheritdoc/>
		public override WorkspaceId Id => WorkspaceId.ForKey(RepoOrigin.Identity(Origin) ?? $"{RemoteScheme}{Machine}/{Folder}");

		/// <summary>The leaf name in that machine's own path style, which may not be this computer's.</summary>
		public override string Label => Folder.TrimEnd('/', '\\') is { Length: > 0 } trimmed ? trimmed[(trimmed.LastIndexOfAny(['/', '\\']) + 1)..] : Folder;

		/// <inheritdoc/>
		public override string Key => $"{RemoteScheme}{Uri.EscapeDataString(Machine)}/{Uri.EscapeDataString(Folder)}/{Uri.EscapeDataString(Origin ?? string.Empty)}";
	}

	private sealed record Nothing : Workspace {
		public override WorkspaceId Id => new("home");

		public override string Label => string.Empty;

		public override string Key => throw new InvalidOperationException("The home screen isn't a workspace to go back to.");
	}
}
