using Weavie.Core.Git;

namespace Weavie.Hosting.Desktop;

/// <summary>
/// What a host that shows one workspace (the headless one) does with a handover: it is taken only when every path
/// belongs to that workspace; otherwise the caller is told which one to boot.
/// </summary>
public static class DesktopHandoff {
	/// <summary>
	/// Decides <paramref name="paths"/> against <paramref name="workspaceRoot"/> (null when no workspace is
	/// open yet), resolving each through <paramref name="toplevel"/> and revealing accepted files with
	/// <paramref name="open"/>.
	/// </summary>
	public static HandoffReply Offer(
		IReadOnlyList<string> paths,
		string? workspaceRoot,
		Func<string, string?> toplevel,
		Action<string> open) {
		ArgumentNullException.ThrowIfNull(paths);
		ArgumentNullException.ThrowIfNull(toplevel);
		ArgumentNullException.ThrowIfNull(open);
		if (paths.Count == 0) {
			return new HandoffReply(true, string.Empty);
		}

		IReadOnlyList<string> roots = workspaceRoot is null ? [] : [workspaceRoot];
		List<OpenTarget> targets = [.. paths.Select(path => OpenTargetResolver.Resolve(path, roots, toplevel(path)))];
		if (targets.FirstOrDefault(target => !string.Equals(target.Root, workspaceRoot, StringComparison.Ordinal))
			is { Root.Length: > 0 } foreign) {
			return new HandoffReply(false, foreign.Root);
		}

		foreach (var target in targets) {
			if (target.File is { } file) {
				open(file);
			}
		}

		return new HandoffReply(true, string.Empty);
	}

	/// <summary>
	/// The git worktree enclosing <paramref name="path"/>, or null when none does. A missing directory or an
	/// unavailable git means no repository, never a launch that dies before showing a window.
	/// </summary>
	public static string? GitToplevel(string path) {
		ArgumentException.ThrowIfNullOrEmpty(path);
		string? directory = Directory.Exists(path) ? path : Path.GetDirectoryName(Path.GetFullPath(path));
		if (directory is null || !Directory.Exists(directory)) {
			return null;
		}

		try {
			return new GitService().FindToplevelAsync(directory).GetAwaiter().GetResult();
		} catch (Exception ex) when (ex is GitException or IOException or UnauthorizedAccessException) {
			return null;
		}
	}
}
