using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Weavie.Core.Editor;
using Weavie.Hosting.Messaging;

namespace Weavie.Hosting;

public sealed partial class HostSession {
	// The page's REVIEW_TAB_KEY.
	private const string ReviewTab = "weavie:review";

	private readonly Lock _editorSessionGate = new();
	private EditorSession _editorSession = EditorSession.Empty;
	// Stamps every host edit; a page snapshot whose basis is older has not applied it and would erase it.
	private long _editorRevision = 1;

	/// <summary>
	/// This session's open editor tabs (paths + opaque view state), in memory for the window's lifetime. Host edits
	/// and page snapshots both write it; a snapshot applies only once the page has applied every host edit.
	/// </summary>
	public EditorSession EditorSession {
		get { lock (_editorSessionGate) { return _editorSession; } }
	}

	internal event Action<EditorSession>? EditorSessionChanged;

	/// <summary>Installs the slot's saved tabs before any page can address this session.</summary>
	internal void SeedEditorSession(EditorSession session) {
		ArgumentNullException.ThrowIfNull(session);
		lock (_editorSessionGate) Commit(session);
	}

	/// <summary>Replaces the tabs with a page snapshot, unless it was taken before the latest host edit.</summary>
	internal bool ApplyPageSnapshot(EditorSession session, long basis) {
		ArgumentNullException.ThrowIfNull(session);
		lock (_editorSessionGate) {
			if (basis < _editorRevision) return false;
			Commit(session);
			return true;
		}
	}

	internal void ReplayEditor(MessageTargetFeature target, Action<string> log) {
		ArgumentNullException.ThrowIfNull(target);
		ArgumentNullException.ThrowIfNull(log);
		lock (_editorSessionGate) {
			target.PublishJson(
				"restore",
				EditorSessionSerialization.BuildRestoreJson(_editorSession, _editorRevision, FileSystem, log));
		}
	}

	internal void OpenEditorOverlay(string path, string kind, EditorOpenIntent intent) => PublishEditorEdit(
		current => WithOpen(current, path, default, preview: false, scratch: false, kind),
		"openOverlay",
		WireJson.Default.EditorOverlayOpened,
		revision => new(path, kind, IntentText(intent), revision));

	/// <summary>Opens the review tab at <paramref name="placement"/>, or where it was left when null.</summary>
	internal void OpenReview(ReviewPlacement? placement) => AskForReview()(placement);

	/// <summary>
	/// Starts work that ends in opening the review tab, which the returned action does. A page showing this session brings
	/// the tab up only while the user is still on the tab they had here; the page notes it, as the saved session trails it.
	/// </summary>
	internal Action<ReviewPlacement?> AskForReview() {
		_editorMessages.Publish("reviewAsked", WireJson.Default.EmptyPayload, EmptyPayload.Value);
		return placement => PublishEditorEdit(
			current => {
				var opened = WithOpen(current, ReviewTab, default, preview: false, scratch: false, "review");
				if (placement is null) return opened;
				var state = JsonSerializer.SerializeToElement(placement, WireJson.Default.ReviewPlacement);
				return opened with { Open = [.. opened.Open.Select(entry => entry.Path == ReviewTab ? entry with { ViewState = state } : entry)] };
			},
			"openReview",
			WireJson.Default.EditorReviewOpened,
			revision => new(placement, revision));
	}

	/// <summary>Opens a changed file at <paramref name="line"/> in the preview tab, on the view that shows its changes.</summary>
	internal void OpenReviewFile(string path, int line) => PublishEditorEdit(
		current => WithOpen(current, path, new FileOpenTarget(line, null), preview: true, scratch: false, kind: null),
		"openReviewFile",
		WireJson.Default.EditorReviewFileOpened,
		revision => new(path, line, revision));

	private void PublishEditorFileOpen(string path, FileOpenTarget target, bool preview, bool rendered, bool scratch, EditorOpenIntent intent) =>
		PublishEditorEdit(
			current => WithOpen(current, path, target, preview, scratch, kind: null),
			"openFile",
			WireJson.Default.EditorFileOpened,
			revision => new(path, target.Line, target.Fragment, preview, rendered, scratch, IntentText(intent), revision));

	private static string IntentText(EditorOpenIntent intent) => intent switch {
		EditorOpenIntent.Navigation => "navigation",
		EditorOpenIntent.Background => "background",
		_ => throw new ArgumentOutOfRangeException(nameof(intent)),
	};

	private void PublishEditorClose(string path) => PublishEditorEdit(
		current => WithClosed(current, path),
		"closeTab",
		WireJson.Default.EditorTabClosed,
		revision => new(path, revision));

	private void PublishEditorEdit<T>(
		Func<EditorSession, EditorSession?> edit,
		string name,
		JsonTypeInfo<T> type,
		Func<long, T> payload) {
		lock (_editorSessionGate) {
			if (edit(_editorSession) is not { } next) return;
			_editorSession = next;
			_editorMessages.Publish(name, type, payload(++_editorRevision));
			EditorSessionChanged?.Invoke(next);
		}
	}

	// Raised under the gate so observers see the edits in the order they were applied.
	private void Commit(EditorSession next) {
		_editorSession = next;
		EditorSessionChanged?.Invoke(next);
	}

	private static EditorSession WithOpen(EditorSession current, string path, FileOpenTarget target, bool preview, bool scratch, string? kind) {
		var open = current.Open.ToList();
		FileOpenTarget? asked = target == default ? null : target;
		int existing = open.FindIndex(entry => IsTab(entry, path, OperatingSystem.IsWindows()));
		if (existing >= 0) {
			var entry = open[existing];
			bool sameKind = (entry.Kind ?? "file") == (kind ?? "file");
			open[existing] = entry with {
				Kind = kind,
				Preview = entry.Preview && preview,
				ViewState = sameKind ? entry.ViewState : null,
				Target = asked ?? (sameKind ? entry.Target : null),
			};
		} else {
			var entry = new EditorSessionEntry {
				Path = path,
				Kind = kind,
				ViewState = null,
				Target = asked,
				Preview = preview,
				Scratch = scratch,
			};
			int priorPreview = preview ? open.FindIndex(candidate => candidate.Preview) : -1;
			if (priorPreview >= 0) {
				open[priorPreview] = entry;
			} else {
				open.Add(entry);
			}
		}

		return current with { Active = path, Open = open };
	}

	private static EditorSession? WithClosed(EditorSession current, string path) {
		bool windows = OperatingSystem.IsWindows();
		int index = current.Open.ToList().FindIndex(entry => IsTab(entry, path, windows));
		if (index < 0) return null;
		var closed = current.Open[index];
		var open = current.Open.Where(entry => !IsTab(entry, path, windows)).ToArray();
		string? active = current.Active;
		if (active is not null && IsTab(closed, active, windows)) {
			active = open.Length == 0 ? null : open[Math.Min(index, open.Length - 1)].Path;
		}

		return current with { Active = active, Open = open };
	}

	// A file path follows its file system's case rule; any other tab's path is an id, such as a dashboard's.
	internal static bool IsTab(EditorSessionEntry entry, string path, bool caseInsensitiveFiles) =>
		string.Equals(
			entry.Path,
			path,
			entry.IsFile && caseInsensitiveFiles
				? StringComparison.OrdinalIgnoreCase
				: StringComparison.Ordinal);
}

internal sealed record EditorOverlayOpened(string Path, string Kind, string Intent, long Revision);

internal sealed record EditorFileOpened(string Path, int? Line, string? Fragment, bool Preview, bool Rendered, bool Scratch, string Intent, long Revision);

/// <summary>Where the review tab opens: a line of one of its files, or a scroll offset. The page's own view state for that tab.</summary>
internal sealed record ReviewPlacement(ReviewLocation? Location, double ScrollTop) {
	/// <summary>The session overview at the top.</summary>
	public static ReviewPlacement Top { get; } = new(null, 0);
}

internal sealed record ReviewLocation(string Path, int Line);

internal sealed record EditorReviewOpened(ReviewPlacement? ViewState, long Revision);

internal sealed record EditorReviewFileOpened(string Path, int Line, long Revision);

internal sealed record EditorTabClosed(string Path, long Revision);
