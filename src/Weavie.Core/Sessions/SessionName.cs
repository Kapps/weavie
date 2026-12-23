namespace Weavie.Core.Sessions;

/// <summary>What a session is called: the name it was given, else its branch's readable name.</summary>
public static class SessionName {
	/// <summary>
	/// A branch's readable name, its leaf after the last <c>/</c> with <c>-</c> and <c>_</c> as spaces:
	/// <c>feature/review-front-door</c> → <c>review front door</c>.
	/// </summary>
	public static string Title(string label) {
		ArgumentException.ThrowIfNullOrEmpty(label);
		string trimmed = label.TrimEnd('/');
		string leaf = trimmed[(trimmed.LastIndexOf('/') + 1)..];
		string title = string.Join(' ', leaf.Split(['-', '_'], StringSplitOptions.RemoveEmptyEntries));
		return title.Length == 0 ? label : title;
	}

	/// <summary>
	/// The name to keep for <paramref name="typed"/>, on one line, or <c>null</c> when it is blank or is what the
	/// session on <paramref name="label"/> is called anyway.
	/// </summary>
	public static string? Given(string typed, string label) {
		ArgumentNullException.ThrowIfNull(typed);
		string name = string.Join(' ', typed.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
		return name.Length == 0 || name == Title(label) ? null : name;
	}
}
