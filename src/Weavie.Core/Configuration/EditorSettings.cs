using System.Text.Json;
using Weavie.Core.Json;
using Weavie.Core.Spelling;

namespace Weavie.Core.Configuration;

/// <summary>
/// Editor-behavior settings — Monaco <c>IEditorOptions</c> as first-class, typed Weavie settings; the editor
/// analogue of <see cref="FontSettings"/>. All are <see cref="ApplyMode.Live"/>: a change re-pushes the
/// resolved options to the web, which applies them with <c>editor.updateOptions</c>.
/// <para>
/// <see cref="SuggestExpandDocs"/>, <see cref="CommentProse"/>, <see cref="PaneShortcutHints"/>,
/// <see cref="FullscreenCenter"/>, and <see cref="VideoAutoplay"/> have no <c>updateOptions</c> field;
/// the web maps them to small custom behaviors. Everything else is a straight passthrough.
/// </para>
/// </summary>
public static class EditorSettings {
	/// <summary>Checks visible prose for spelling mistakes.</summary>
	public const string SpellCheck = "editor.spellCheck";
	/// <summary>The spelling dictionary the page asks each checking host for.</summary>
	public const string SpellCheckLocale = "editor.spellCheckLocale";
	/// <summary>Inline type/parameter-name hints (the greyed <c>: Type</c> / <c>name:</c> annotations).</summary>
	public const string InlayHints = "editor.inlayHints";

	/// <summary>The minimap (code overview) on the editor's right edge.</summary>
	public const string Minimap = "editor.minimap";

	/// <summary>Colorize matching bracket pairs by nesting depth.</summary>
	public const string BracketPairColorization = "editor.bracketPairColorization";

	/// <summary>Animate editor scrolling.</summary>
	public const string SmoothScrolling = "editor.smoothScrolling";

	/// <summary>Animate caret movement.</summary>
	public const string CursorSmoothCaretAnimation = "editor.cursorSmoothCaretAnimation";

	/// <summary>Render whitespace characters (spaces/tabs).</summary>
	public const string RenderWhitespace = "editor.renderWhitespace";

	/// <summary>Allow scrolling past the last line.</summary>
	public const string ScrollBeyondLastLine = "editor.scrollBeyondLastLine";

	/// <summary>Multiplier on the distance one mouse-wheel notch scrolls.</summary>
	public const string MouseWheelScrollSensitivity = "editor.mouseWheelScrollSensitivity";

	/// <summary>Multiplier on the scroll distance while Alt is held.</summary>
	public const string FastScrollSensitivity = "editor.fastScrollSensitivity";

	/// <summary>Middle-click then move the mouse to scroll continuously, on any scrollable surface.</summary>
	public const string MiddleClickAutoscroll = "editor.middleClickAutoscroll";

	/// <summary>Wrap long lines.</summary>
	public const string WordWrap = "editor.wordWrap";

	/// <summary>Line-number gutter style.</summary>
	public const string LineNumbers = "editor.lineNumbers";

	/// <summary>Cursor blinking style.</summary>
	public const string CursorBlinking = "editor.cursorBlinking";

	/// <summary>Current-line highlight style.</summary>
	public const string RenderLineHighlight = "editor.renderLineHighlight";

	/// <summary>Pin enclosing scopes to the top while scrolling.</summary>
	public const string StickyScroll = "editor.stickyScroll";

	/// <summary>The longest file, in lines, that shows sticky scroll — it re-requests the file's whole symbol tree.</summary>
	public const string StickyScrollMaxLines = "editor.stickyScrollMaxLines";

	/// <summary>Enable font ligatures.</summary>
	public const string FontLigatures = "editor.fontLigatures";

	/// <summary>Show indentation guide lines.</summary>
	public const string IndentGuides = "editor.indentGuides";

	/// <summary>Delay (ms) before the hover tooltip appears; 0 = instant.</summary>
	public const string HoverDelay = "editor.hoverDelay";

	/// <summary>Auto-expand the documentation flyout beside the autocomplete list (custom behavior).</summary>
	public const string SuggestExpandDocs = "editor.suggest.expandDocs";

	/// <summary>Which comments render as styled prose — none/documentation/multiline/all (custom behavior).</summary>
	public const string CommentProse = "editor.commentProse";

	/// <summary>Show the Ctrl+N pane-switch shortcut hint badges on the panes (custom behavior).</summary>
	public const string PaneShortcutHints = "editor.paneShortcutHints";

	/// <summary>The reference used to center the fullscreen pane column.</summary>
	public const string FullscreenCenter = "editor.fullscreenCenter";

	/// <summary>Start playback when a video file opens in the media pane (custom behavior).</summary>
	public const string VideoAutoplay = "editor.videoAutoplay";

	/// <summary>Which lines carry the faded Git blame annotation — none/the cursor's/every line (custom behavior).</summary>
	public const string GitBlame = "editor.gitBlame";

	/// <summary>The longest file, in lines, that is blamed — Git's cost scales with file size times history.</summary>
	public const string GitBlameMaxLines = "editor.gitBlameMaxLines";

	/// <summary>Whether Markdown files open rendered (and editable in place) or as source.</summary>
	public const string MarkdownView = "editor.markdownView";

	/// <summary>Whether a rendered Markdown file shows word changes on the current change only, or on every change.</summary>
	public const string MarkdownChangeMarks = "editor.markdownChangeMarks";

	/// <summary>Whether the session overview remembers collapsed sections for all sessions or per session.</summary>
	public const string ReviewOverviewCollapse = "editor.reviewOverviewCollapse";

	/// <summary>Whether pull request review threads show in editors and are stepped through.</summary>
	public const string ReviewComments = "editor.reviewComments";

	/// <summary>Whether agent review hints show in editors and are stepped through.</summary>
	public const string ReviewHints = "editor.reviewHints";

	/// <summary>Whether stepping through comments and hints includes resolved and outdated threads.</summary>
	public const string ReviewStepSettled = "editor.reviewStepSettled";

	/// <summary>Whether a prompt sent from an editor selection shows the agent's reply under that selection.</summary>
	public const string InlineReplies = "editor.inlineReplies";

	/// <summary>Whether the unified review shows each test of a test file collapsed to its name line.</summary>
	public const string ReviewCollapseTests = "editor.reviewCollapseTests";

	/// <summary>How many screens of files past the ones on screen the unified review mounts while it rests.</summary>
	public const string ReviewScreensAhead = "editor.reviewScreensAhead";

	/// <summary>Every editor-option key — the host subscribes to all of them to re-push on any change.</summary>
	public static readonly IReadOnlyList<string> Keys = [
		SpellCheck, SpellCheckLocale,
		InlayHints, Minimap, BracketPairColorization, SmoothScrolling, CursorSmoothCaretAnimation,
		RenderWhitespace, ScrollBeyondLastLine, MouseWheelScrollSensitivity, FastScrollSensitivity,
		MiddleClickAutoscroll, WordWrap, LineNumbers, CursorBlinking, RenderLineHighlight,
		StickyScroll, StickyScrollMaxLines, FontLigatures, IndentGuides, HoverDelay, SuggestExpandDocs, CommentProse, PaneShortcutHints,
		VideoAutoplay, GitBlame, GitBlameMaxLines, ReviewOverviewCollapse, MarkdownView, MarkdownChangeMarks, FullscreenCenter,
		ReviewComments, ReviewHints, ReviewStepSettled, ReviewCollapseTests, ReviewScreensAhead, InlineReplies,
	];

	/// <summary>The <see cref="GitBlame"/> value meaning "no annotation" — what the toggle command turns off to.</summary>
	public const string GitBlameOff = "off";

	/// <summary>
	/// The <see cref="GitBlame"/> default: only the cursor's line is annotated. Also what the toggle command
	/// turns back on to.
	/// </summary>
	public const string GitBlameCurrentLine = "currentLine";

	/// <summary>The <see cref="GitBlame"/> value annotating each line that starts a commit's run.</summary>
	public const string GitBlameAll = "all";

	// Monaco's standard default; long enough to avoid flicker on a quick mouse pass. 0 (instant) is the floor.
	private const long DefaultHoverDelay = 300;
	private const long MaxHoverDelay = 5000;

	// A long file with real history takes Git seconds to blame (6s for 260k lines over 100 commits).
	private const long DefaultGitBlameMaxLines = 5000;

	// Sticky scroll asks the language server for every symbol in the file after each typing pause: 151 MB and ~8s for
	// a 260k-line generated file.
	private const long DefaultStickyScrollMaxLines = 5000;
	private const long DefaultReviewScreensAhead = 3;
	private const long MaxReviewScreensAhead = 6;
	private const long MaxFileLineLimit = 10_000_000;

	private const long DefaultMouseWheelScrollSensitivity = 1;
	private const long DefaultFastScrollSensitivity = 5;
	private const long MinScrollSensitivity = 1;
	private const long MaxScrollSensitivity = 20;

	/// <summary>Registers every editor-behavior setting into <paramref name="registry"/>.</summary>
	public static void Register(SettingsRegistry registry) {
		ArgumentNullException.ThrowIfNull(registry);
		registry.Register(Toggle(SpellCheck, "Underline misspelled words in identifiers, prose, comments, and strings.", ["spelling", "spell check"], true));

		registry.Register(new SettingDefinition {
			Key = SpellCheckLocale,
			Kind = SettingKind.String,
			Owner = SettingOwner.Device,
			Default = "en",
			Apply = ApplyMode.Live,
			Description = "Spelling dictionary. English (en) accepts US, Canadian, and British spellings plus technical vocabulary. Mixed English is bundled; a regional dictionary or another language downloads the first time a machine checks spelling with it. Set it with setSetting; weavie.spell.setLocale without arguments lists locale codes.",
			Aliases = ["spelling language", "spelling locale", "dictionary language"],
			Validate = value => value is string locale && SpellLanguages.IsLocaleCode(locale)
				? ValidationResult.Success
				: ValidationResult.Failure(SpellLanguages.LocaleCodeHint),
		});

		registry.Register(new SettingDefinition {
			Key = InlayHints,
			Kind = SettingKind.String,
			Owner = SettingOwner.Device,
			Description = "Inline type and parameter-name hints in the editor (the greyed ': Type' and "
				+ "'name:' annotations). 'offInReviews' hides them in the review of all changed files and shows "
				+ "them everywhere else; the other values apply everywhere. 'offUnlessPressed' hides them until "
				+ "you hold Ctrl+Alt; 'onUnlessPressed' shows them until you do.",
			Aliases = ["inlay hints", "type hints", "parameter hints", "inline hints", "parameter name hints"],
			AllowedValues = ["offInReviews", "on", "off", "offUnlessPressed", "onUnlessPressed"],
			Apply = ApplyMode.Live,
			Default = "offInReviews",
		});

		registry.Register(Toggle(Minimap, "Show the minimap (code overview) on the editor's right edge.",
			["minimap", "code overview", "code map"], false));
		registry.Register(Toggle(BracketPairColorization,
			"Colorize matching bracket pairs by nesting depth.",
			["bracket pair colorization", "bracket colors", "rainbow brackets"], true));
		registry.Register(Toggle(SmoothScrolling, "Animate editor and terminal scrolling instead of jumping.",
			["smooth scrolling", "animated scrolling"], true));
		registry.Register(Choice(CursorSmoothCaretAnimation, "Animate the cursor's caret as it moves.",
			["cursor animation", "caret animation", "smooth caret"], ["off", "on", "explicit"], "off"));
		registry.Register(Choice(RenderWhitespace, "Render whitespace characters (spaces and tabs).",
			["render whitespace", "show whitespace", "show spaces and tabs"],
			["none", "boundary", "selection", "trailing", "all"], "none"));
		registry.Register(Toggle(ScrollBeyondLastLine, "Allow scrolling past the last line of the file.",
			["scroll beyond last line", "scroll past end"], true));

		registry.Register(Ranged(MouseWheelScrollSensitivity,
			"How far one mouse-wheel notch scrolls the editor, as a multiplier. Defaults to Monaco's standard 1. "
				+ "The Linux host normalizes its smaller wheel delta before applying this preference.",
			["scroll speed", "mouse wheel speed", "scroll sensitivity", "mouse wheel scroll sensitivity",
				"lines per scroll", "wheel scroll speed", "scroll faster", "scroll slower"],
			DefaultMouseWheelScrollSensitivity, MinScrollSensitivity, MaxScrollSensitivity, "times"));
		registry.Register(Ranged(FastScrollSensitivity,
			"How far the editor scrolls while Alt is held, as a multiplier applied on top of "
				+ "editor.mouseWheelScrollSensitivity — the two multiply, so the defaults make Alt-scroll 5x a "
				+ "normal notch.",
			["fast scroll", "fast scroll sensitivity", "alt scroll speed", "fast scrolling"],
			DefaultFastScrollSensitivity, MinScrollSensitivity, MaxScrollSensitivity, "times"));
		registry.Register(Toggle(MiddleClickAutoscroll,
			"Middle-click, then move the mouse to scroll continuously — further from the click point scrolls "
				+ "faster. Middle-click again (or press Escape) to stop. Applies on every platform, to the editor "
				+ "and to every scrollable pane — the agent transcript, the file tree, the session rail. On by "
				+ "default.",
			["middle click autoscroll", "autoscroll", "auto scroll", "middle mouse scrolling", "middle click scroll",
				"scroll on middle click", "drag to scroll"],
			true));

		// Common preferences (defaults = Monaco's).
		registry.Register(Choice(WordWrap, "Wrap long lines so they stay within the viewport.",
			["word wrap", "line wrap", "wrap lines"], ["off", "on", "wordWrapColumn", "bounded"], "off"));
		registry.Register(Choice(LineNumbers, "How line numbers are shown in the gutter.",
			["line numbers", "gutter numbers", "relative line numbers"], ["on", "off", "relative", "interval"], "on"));
		registry.Register(Choice(CursorBlinking, "Cursor blinking style.",
			["cursor blinking", "caret blinking", "cursor style"], ["blink", "smooth", "phase", "expand", "solid"], "blink"));
		registry.Register(Choice(RenderLineHighlight, "How the current line is highlighted.",
			["line highlight", "current line highlight", "active line highlight"], ["none", "gutter", "line", "all"], "line"));
		registry.Register(Toggle(StickyScroll,
			"Pin the enclosing scopes (namespace/class/method) to the top of the editor as you scroll.",
			["sticky scroll", "sticky headers", "pinned scopes"], true));
		registry.Register(Ranged(StickyScrollMaxLines,
			"The longest file, in lines, that shows sticky scroll. Sticky scroll asks the language server for every "
				+ "symbol in the file after each pause in typing, which takes seconds on a long (often generated) file, so "
				+ "longer files don't show it. Defaults to 5000.",
			["sticky scroll limit", "sticky scroll max lines", "sticky scroll large files", "sticky headers large files"],
			DefaultStickyScrollMaxLines, 1, MaxFileLineLimit, "lines"));
		registry.Register(Toggle(FontLigatures, "Enable font ligatures (for fonts that provide them).",
			["font ligatures", "ligatures", "coding ligatures"], false));
		registry.Register(Toggle(IndentGuides, "Show indentation guide lines.",
			["indent guides", "indentation guides", "indent lines"], true));

		registry.Register(Ranged(HoverDelay,
			"Delay in milliseconds before the hover tooltip appears over a symbol. "
				+ "Defaults to 300 (Monaco's standard); 0 means it appears instantly.",
			["hover delay", "hover duration", "hover time", "tooltip delay", "tooltip duration"],
			DefaultHoverDelay, 0, MaxHoverDelay, "milliseconds"));

		registry.Register(Toggle(SuggestExpandDocs,
			"Auto-expand the documentation panel beside the autocomplete list, so a function's docs and "
				+ "signature show automatically without pressing Ctrl+Space.",
			["suggestion docs", "completion documentation", "expand suggestion docs", "autocomplete docs",
				"show completion documentation"],
			true));

		registry.Register(Choice(CommentProse,
			"Render comments as styled prose — markers stripped, italic, with inline `code` chips — line-for-line, "
				+ "preserving your line breaks. Click a rendered comment (or arrow into it) to edit its source. "
				+ "'none' renders nothing; 'documentation' only doc comments (///, /** */), including single-line; "
				+ "'multiline' also any comment spanning 2+ lines; 'all' also lone single-line comments.",
			["comment prose", "render comments", "pretty comments", "comment rendering", "prose comments",
				"format comments"],
			["none", "documentation", "multiline", "all"], "documentation"));

		registry.Register(Choice(MarkdownView,
			"How Markdown files open. 'preview' (the default) shows the rendered document, where clicking a block "
				+ "edits its Markdown in place; 'source' opens the raw text. The Source/Preview toggle still "
				+ "switches any one file.",
			["markdown view", "markdown preview", "open markdown", "default markdown mode", "markdown source",
				"edit markdown preview"],
			["preview", "source"], "preview"));

		registry.Register(Choice(MarkdownChangeMarks,
			"How a rendered Markdown file with pending agent changes marks changed words. 'current' (the default) "
				+ "marks only the change you're looking at; every other changed block shows a margin bar. 'all' marks "
				+ "the words of every changed block at once.",
			["markdown change marks", "markdown diff words", "show all word changes", "markdown word diff",
				"rendered diff"],
			["current", "all"], "current"));

		registry.Register(Toggle(PaneShortcutHints,
			"Show the Ctrl+N pane-switch shortcut hint badges in the pane headers and the editor tab bar. "
				+ "On by default; turn it off to hide them once the shortcuts are familiar.",
			["pane shortcuts", "pane shortcut hints", "shortcut badges", "ctrl+n hints", "pane numbers",
				"hide shortcut hints"],
			true));

		registry.Register(Choice(FullscreenCenter,
			"Center the fullscreen pane on the 'window' (the default) or its 'container' beside the session panel. "
				+ "Window centering keeps the column centered on screen when space permits; wide columns stay inside "
				+ "the pane area. Applies immediately.",
			["fullscreen center", "fullscreen alignment", "center on window", "zen mode centering"],
			["window", "container"], "window"));

		registry.Register(Toggle(VideoAutoplay,
			"Start playback automatically when a video file opens in the media pane. On by default; "
				+ "turn it off to open videos paused.",
			["video autoplay", "autoplay video", "autoplay", "auto play videos", "play videos automatically"],
			true));

		registry.Register(Choice(GitBlame,
			"Show who last changed a line as a faded annotation at the end of it — author, when, and the commit "
				+ "subject. Click one to see the change that line came from, its pull request, and the other commits "
				+ "that touched the line or the file. 'currentLine' (the default) annotates only the line the cursor "
				+ "is on; 'all' annotates every line that starts a commit's run, so a stretch of lines from one "
				+ "commit is labelled once at its top rather than on every line; 'off' none.",
			["git blame", "blame", "blame annotations", "git lens", "gitlens", "line authorship", "who wrote this",
				"inline blame", "commit annotations"],
			[GitBlameOff, GitBlameCurrentLine, GitBlameAll], GitBlameCurrentLine));

		registry.Register(Ranged(GitBlameMaxLines,
			"The longest file, in lines, that Git blame runs for. Blaming a long file with real history takes Git "
				+ "seconds, so longer files (often generated ones) carry no blame annotations, and Show Blame says why. "
				+ "Defaults to 5000.",
			["git blame limit", "blame max lines", "blame large files", "blame size limit", "skip blame"],
			DefaultGitBlameMaxLines, 1, MaxFileLineLimit, "lines"));

		registry.Register(Choice(ReviewOverviewCollapse,
			"What remembers the session overview's collapsed sections (Commits, Checks, …) at the top of the review "
				+ "tab: 'global' (the default) collapses a section in every session at once; 'session' remembers each "
				+ "session's own.",
			["overview collapse", "collapsed sections", "review overview sections", "remember collapsed sections",
				"session overview", "front door"],
			["global", "session"], "global"));

		registry.Register(Toggle(ReviewComments,
			"Show pull request review threads in editors, and step through them with Next Comment or Hint.",
			["pr comments", "review comments", "show pr comments", "hide pr comments", "pull request threads"], true));

		registry.Register(Toggle(ReviewHints,
			"Show agent review hints in editors, and step through them with Next Comment or Hint.",
			["review hints", "show review hints", "hide review hints", "agent findings"], true));

		registry.Register(Toggle(ReviewStepSettled,
			"Include resolved and outdated pull request threads when stepping with Next Comment or Hint.",
			["resolved comments", "outdated comments", "step resolved threads"], false));

		registry.Register(Toggle(ReviewCollapseTests,
			"Collapse each test in a reviewed test file to its name line, for files the workspace's test profile matches.",
			["collapse tests", "fold tests", "test blocks in review", "review test files"], true));

		registry.Register(Toggle(InlineReplies,
			"Show the agent's reply under an editor selection after sending a comment on it, as well as in the agent pane.",
			["inline replies", "inline reply", "inline response", "reply in editor", "answer next to code"], true));

		registry.Register(Ranged(ReviewScreensAhead,
			"How many screens of files past the ones on screen the unified review prepares while it rests, at most "
				+ "eight files a side, so scrolling into them builds nothing mid-scroll. 0 prepares a file only as it "
				+ "nears the screen.",
			["review screens ahead", "review files ahead", "review preload", "review scroll stutter",
				"preload review files", "review scroll stalls"],
			DefaultReviewScreensAhead, 0, MaxReviewScreensAhead, "screens"));
	}

	/// <summary>
	/// Serializes the resolved editor options for bootstrap injection or a settings feature event.
	/// </summary>
	public static string BuildJson(SettingsStore store) {
		ArgumentNullException.ThrowIfNull(store);
		return JsonWrite.ToText(writer => WriteOptions(writer, store));
	}

	// Fallback-free Require* accessors: a literal default here would be a second source that can drift, so a
	// misregistered setting throws rather than silently serializing a stale literal.
	private static void WriteOptions(Utf8JsonWriter writer, SettingsStore store) {
		writer.WriteStartObject();
		writer.WriteBoolean("spellCheck", store.RequireBool(SpellCheck));
		writer.WriteString("spellCheckLocale", store.RequireString(SpellCheckLocale));
		writer.WriteString("inlayHints", store.RequireString(InlayHints));
		writer.WriteBoolean("minimap", store.RequireBool(Minimap));
		writer.WriteBoolean("bracketPairColorization", store.RequireBool(BracketPairColorization));
		writer.WriteBoolean("smoothScrolling", store.RequireBool(SmoothScrolling));
		writer.WriteString("cursorSmoothCaretAnimation", store.RequireString(CursorSmoothCaretAnimation));
		writer.WriteString("renderWhitespace", store.RequireString(RenderWhitespace));
		writer.WriteBoolean("scrollBeyondLastLine", store.RequireBool(ScrollBeyondLastLine));
		writer.WriteNumber("mouseWheelScrollSensitivity", store.RequireInt(MouseWheelScrollSensitivity));
		writer.WriteNumber("fastScrollSensitivity", store.RequireInt(FastScrollSensitivity));
		writer.WriteBoolean("middleClickAutoscroll", store.RequireBool(MiddleClickAutoscroll));
		writer.WriteString("wordWrap", store.RequireString(WordWrap));
		writer.WriteString("lineNumbers", store.RequireString(LineNumbers));
		writer.WriteString("cursorBlinking", store.RequireString(CursorBlinking));
		writer.WriteString("renderLineHighlight", store.RequireString(RenderLineHighlight));
		writer.WriteBoolean("stickyScroll", store.RequireBool(StickyScroll));
		writer.WriteNumber("stickyScrollMaxLines", store.RequireInt(StickyScrollMaxLines));
		writer.WriteBoolean("fontLigatures", store.RequireBool(FontLigatures));
		writer.WriteBoolean("indentGuides", store.RequireBool(IndentGuides));
		writer.WriteNumber("hoverDelay", store.RequireInt(HoverDelay));
		writer.WriteBoolean("suggestExpandDocs", store.RequireBool(SuggestExpandDocs));
		writer.WriteString("commentProse", store.RequireString(CommentProse));
		writer.WriteString("markdownView", store.RequireString(MarkdownView));
		writer.WriteString("markdownChangeMarks", store.RequireString(MarkdownChangeMarks));
		writer.WriteBoolean("paneShortcutHints", store.RequireBool(PaneShortcutHints));
		writer.WriteString("fullscreenCenter", store.RequireString(FullscreenCenter));
		writer.WriteBoolean("videoAutoplay", store.RequireBool(VideoAutoplay));
		writer.WriteString("gitBlame", store.RequireString(GitBlame));
		writer.WriteNumber("gitBlameMaxLines", store.RequireInt(GitBlameMaxLines));
		writer.WriteString("reviewOverviewCollapse", store.RequireString(ReviewOverviewCollapse));
		writer.WriteBoolean("reviewComments", store.RequireBool(ReviewComments));
		writer.WriteBoolean("reviewHints", store.RequireBool(ReviewHints));
		writer.WriteBoolean("reviewStepSettled", store.RequireBool(ReviewStepSettled));
		writer.WriteBoolean("reviewCollapseTests", store.RequireBool(ReviewCollapseTests));
		writer.WriteNumber("reviewScreensAhead", store.RequireInt(ReviewScreensAhead));
		writer.WriteBoolean("inlineReplies", store.RequireBool(InlineReplies));
		writer.WriteEndObject();
	}

	private static SettingDefinition Toggle(
		string key, string description, IReadOnlyList<string> aliases, bool def) =>
		new() {
			Key = key,
			Kind = SettingKind.Bool,
			Owner = SettingOwner.Device,
			Description = description,
			Aliases = aliases,
			Apply = ApplyMode.Live,
			Default = def,
		};

	private static SettingDefinition Choice(
		string key, string description, IReadOnlyList<string> aliases, IReadOnlyList<string> allowed, string def) =>
		new() {
			Key = key,
			Kind = SettingKind.String,
			Owner = SettingOwner.Device,
			Description = description,
			Aliases = aliases,
			AllowedValues = allowed,
			Apply = ApplyMode.Live,
			Default = def,
		};

	// A bounded integer setting. Out-of-range fails loudly at the surface that set it — never clamped.
	private static SettingDefinition Ranged(
		string key, string description, IReadOnlyList<string> aliases, long def, long min, long max,
		string unit) =>
		new() {
			Key = key,
			Kind = SettingKind.Int,
			Owner = SettingOwner.Device,
			Description = description,
			Aliases = aliases,
			Apply = ApplyMode.Live,
			Default = def,
			Validate = value => value is long number && number >= min && number <= max
				? ValidationResult.Success
				: ValidationResult.Failure($"{key} must be between {min} and {max} {unit}."),
		};
}
