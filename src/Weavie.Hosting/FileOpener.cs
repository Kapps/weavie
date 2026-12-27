using Weavie.Core.Editor;
using Weavie.Core.Git;
using Weavie.Core.Workspaces;
using Weavie.Hosting.Messaging;

namespace Weavie.Hosting;

/// <summary>
/// Pushes a file open to the web to reveal at a line. Shared by clickable terminal file:line links and the
/// MCP <c>openFile</c> tool; relative paths resolve against the workspace, absolute ones open wherever they
/// point. A relative path that doesn't resolve is recovered by suffix match against the workspace index
/// (see <see cref="OpenAsync(string,int?,bool,bool,EditorOpenIntent)"/>). A null line means "no target": an already-open tab
/// keeps the user's scroll position instead of jumping.
/// </summary>
public sealed class FileOpener : IAsyncDisposable {
	private readonly ViewFeatureChannel _view;
	private readonly MessageFeatureChannel _notifications;
	private readonly FileProviderService _files;
	private readonly string _workspaceRoot;
	private readonly Func<CancellationToken, Task<IReadOnlyList<string>>> _listFiles;
	private readonly Action<string, FileOpenTarget, bool, bool, bool, EditorOpenIntent> _openFile;
	private readonly SessionTaskScope _background =
		new(message => Console.Error.WriteLine($"[weavie] file opener: {message}"));

	/// <summary>Resolves durable editor opens through <paramref name="openFile"/>, presentation-only prompts
	/// through <paramref name="view"/>, reads through <paramref name="files"/>, and resolves relative paths
	/// against <paramref name="workspaceRoot"/> and the workspace's files from <paramref name="listFiles"/>.</summary>
	public FileOpener(
		ViewFeatureChannel view,
		MessageFeatureChannel notifications,
		FileProviderService files,
		string workspaceRoot,
		Func<CancellationToken, Task<IReadOnlyList<string>>> listFiles,
		Action<string, FileOpenTarget, bool, bool, bool, EditorOpenIntent> openFile) {
		ArgumentNullException.ThrowIfNull(view);
		ArgumentNullException.ThrowIfNull(notifications);
		ArgumentNullException.ThrowIfNull(files);
		ArgumentException.ThrowIfNullOrEmpty(workspaceRoot);
		ArgumentNullException.ThrowIfNull(listFiles);
		ArgumentNullException.ThrowIfNull(openFile);
		_view = view;
		_notifications = notifications;
		_files = files;
		_workspaceRoot = workspaceRoot;
		_listFiles = listFiles;
		_openFile = openFile;
	}

	/// <summary>Runs <see cref="OpenAsync(string,int?,bool,bool,bool,EditorOpenIntent,CancellationToken)"/> in this opener's owned lifetime.</summary>
	public void Open(string path, int? line, bool preview, bool scratch, EditorOpenIntent intent) =>
		_ = _background.Run(ct => OpenAsync(path, line, preview, rendered: false, scratch, intent, ct));

	/// <summary>
	/// Pushes an <c>open-file</c> so the web opens the file (Monaco working copy, or the media pane for
	/// images/video) and reveals the 1-based <paramref name="line"/>, or — when it is null — leaves an
	/// already-open tab at the position the user left it. No content rides along — the web reads disk through
	/// the fs provider. <paramref name="preview"/> opens a reusable preview tab; <paramref name="scratch"/> marks an
	/// untitled buffer shown as "Untitled-N". A relative path that doesn't resolve (a link missing its leading
	/// folders, or a bare filename) is suffix-matched against the workspace index: one hit opens it, several
	/// open Go-to-File preloaded with the reference, none toasts (as does an unresolvable rooted path).
	/// True when the file opened or the user was offered the choice.
	/// </summary>
	public Task<bool> OpenAsync(string path, int? line, bool preview, bool scratch, EditorOpenIntent intent) =>
		OpenAsync(path, line, preview, rendered: false, scratch, intent, CancellationToken.None);

	/// <summary>
	/// As <see cref="OpenAsync(string,int?,bool,bool,EditorOpenIntent)"/>, cancelled with its owning operation.
	/// <paramref name="rendered"/> shows the file's rendered view when it has one.
	/// </summary>
	public Task<bool> OpenAsync(
		string path,
		int? line,
		bool preview,
		bool rendered,
		bool scratch,
		EditorOpenIntent intent,
		CancellationToken ct) =>
		OpenAsync(path, new FileOpenTarget(line, null), preview, rendered, scratch, intent, ct);

	internal async Task<bool> OpenAsync(
		string path,
		FileOpenTarget target,
		bool preview,
		bool rendered,
		bool scratch,
		EditorOpenIntent intent,
		CancellationToken ct) {
		ct.ThrowIfCancellationRequested();
		path = WorkspacePaths.ExpandHome(path);
		string resolved = ResolvePath(path);
		if (_files.ExistingFilePath(resolved) is { } existing) {
			_openFile(existing, target, preview, rendered, scratch, intent);
			return true;
		}

		if (await TryOpenBySuffixAsync(path, target, preview, rendered, scratch, intent, ct).ConfigureAwait(false)) {
			return true;
		}

		// A refusal toasts — the user clicked something (an omnibar row, a terminal link) and a silent drop
		// reads as the app ignoring them. A background open's caller gets the failure and can retry.
		Console.Error.WriteLine($"[weavie] reveal-file: not found: {resolved}");
		if (intent != EditorOpenIntent.Background) {
			_notifications.Publish(
				"show",
				WireJson.Default.ToastMessage,
				ToastMessage.Plain("warn", $"Couldn't open {Path.GetFileName(resolved)} — it's missing or unreadable."));
		}

		return false;
	}

	private string ResolvePath(string path) {
		if (Path.IsPathFullyQualified(path)) {
			return path;
		}

		// A terminal running WSL can give its Windows host a drive path spelled /mnt/c/….
		if (OperatingSystem.IsWindows() && path is ['/', 'm', 'n', 't', '/', var drive, '/', ..] && char.IsAsciiLetter(drive)) {
			path = $"{char.ToUpperInvariant(drive)}:{path[6..]}";
		}

		return Path.GetFullPath(path, _workspaceRoot);
	}

	/// <summary>
	/// The recovery for a relative reference that didn't resolve: suffix-match it against the workspace index
	/// (off the calling thread — matching a big worktree is slow). One hit re-opens it; several push
	/// <c>focus-omnibar</c> so the user picks from Go-to-File preloaded with the reference. False (→ the caller
	/// toasts) for a rooted path, no match, a failed listing, or several matches when a background open can't take
	/// the keyboard or no page displays the session.
	/// </summary>
	private async Task<bool> TryOpenBySuffixAsync(
		string path,
		FileOpenTarget target,
		bool preview,
		bool rendered,
		bool scratch,
		EditorOpenIntent intent,
		CancellationToken ct) {
		if (Path.IsPathRooted(path)) {
			return false;
		}

		IReadOnlyList<string> matches;
		try {
			var files = await _listFiles(ct).ConfigureAwait(false);
			matches = await Task.Run(() => PathSuffixMatcher.Match(files, path), ct).ConfigureAwait(false);
		} catch (Exception ex) when (ex is GitException or IOException or UnauthorizedAccessException) {
			Console.Error.WriteLine($"[weavie] reveal-file: suffix match failed: {ex.Message}");
			return false;
		}

		if (matches.Count == 1) {
			// Re-enter with the matched absolute path (rooted, so no recursion).
			return await OpenAsync(matches[0], target, preview, rendered, scratch, intent, ct).ConfigureAwait(false);
		}

		return matches.Count > 1
			&& intent != EditorOpenIntent.Background
			&& _view.TryPublish("focusOmnibar", WireJson.Default.OmnibarFocus, new(PathSuffixMatcher.Normalize(path), target.Line, target.Fragment));
	}

	/// <inheritdoc/>
	public ValueTask DisposeAsync() => _background.DisposeAsync();
}

/// <summary>A position within an opened file. The editor resolves a fragment against its live document.</summary>
public readonly record struct FileOpenTarget(int? Line, string? Fragment) {
	/// <summary>The one-based source line for a numeric reveal.</summary>
	public int? Line { get; } = Line is { } value ? Math.Max(1, value) : null;
}

internal sealed record OmnibarFocus(string Query, int? Line, string? Fragment);
