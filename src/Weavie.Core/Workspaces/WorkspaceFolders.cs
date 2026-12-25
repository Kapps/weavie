using Weavie.Core.FileSystem;
using Weavie.Core.Git;

namespace Weavie.Core.Workspaces;

/// <summary>One folder a person can open as a workspace.</summary>
/// <param name="Name">Its leaf name.</param>
/// <param name="Path">Its absolute path.</param>
/// <param name="Repo">Whether it is a git checkout.</param>
/// <param name="Match">Whether it is a checkout of the repo that was asked for.</param>
public sealed record WorkspaceFolder(string Name, string Path, bool Repo, bool Match);

/// <summary>The folders inside <paramref name="Path"/>, and where ".." leads (null at the top).</summary>
public sealed record WorkspaceFolderListing(string Path, string? Parent, IReadOnlyList<WorkspaceFolder> Folders);

/// <summary>Finds folders on this machine to open as workspaces, recognising a repo by its <c>origin</c>.</summary>
public sealed class WorkspaceFolders(IFileSystem files, IGitService git) {
	/// <summary>
	/// The visible folders directly inside <paramref name="path"/>, by name. Each checkout's <c>origin</c> is read only
	/// when there is an <paramref name="origin"/> to match, and nothing below a listed folder is searched.
	/// </summary>
	public async Task<WorkspaceFolderListing> ListAsync(string path, string? origin, CancellationToken ct) {
		var browser = new WorkspaceBrowser(files, path);
		var folders = await Task.WhenAll(browser.List(null)
			.Where(entry => entry.IsDirectory && !entry.Name.StartsWith('.'))
			.Select(async entry => {
				bool repo = IsCheckout(entry.Path);
				bool match = repo && origin is not null && RepoOrigin.Same(origin, await OriginAsync(entry.Path, ct).ConfigureAwait(false));
				return new WorkspaceFolder(entry.Name, entry.Path, repo, match);
			})).ConfigureAwait(false);
		return new(browser.Root, Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(browser.Root)), folders);
	}

	/// <summary>The first of <paramref name="folders"/> that is a checkout of <paramref name="origin"/>, or null.</summary>
	public async Task<string?> FindAsync(IEnumerable<string> folders, string origin, CancellationToken ct) {
		ArgumentNullException.ThrowIfNull(folders);
		foreach (string folder in folders) {
			if (RepoOrigin.Same(origin, await OriginAsync(folder, ct).ConfigureAwait(false))) return folder;
		}
		return null;
	}

	/// <summary><paramref name="folder"/>'s <c>origin</c>, or null for a plain folder or a repo without one.</summary>
	public async Task<string?> OriginAsync(string folder, CancellationToken ct) =>
		IsCheckout(folder) ? await git.GetRemoteUrlAsync(folder, "origin", ct).ConfigureAwait(false) : null;

	// A linked worktree's .git is a file. A subfolder of a repo isn't a checkout: it has the repo's origin, but isn't the repo.
	private bool IsCheckout(string folder) {
		string marker = Path.Combine(folder, ".git");
		return files.DirectoryExists(marker) || files.FileExists(marker);
	}
}
