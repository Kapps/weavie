namespace Weavie.Core.Editor;

/// <summary>Why a file is being opened in the editor, which decides whether it may take over the pane.</summary>
public enum EditorOpenIntent {
	/// <summary>The user navigated here: the file takes the pane, leaving whatever surface covered it.</summary>
	Navigation,

	/// <summary>Opened for the user while they work elsewhere: it neither takes focus nor switches their view.</summary>
	Background,

	/// <summary>Ready some time after it was asked for: as <see cref="Navigation"/>, unless the user has moved on since.</summary>
	Answer,
}
