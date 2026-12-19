using System.Text.Json;

namespace Weavie.Core.Commands;

/// <summary>
/// Which world executes a command's handler. The declaration always lives in Core; the handler is
/// registered on whichever side owns the action.
/// </summary>
public enum CommandLocation {
	/// <summary>The handler lives in the Solid web app (focus a pane, toggle the diff layout, open the omnibar).</summary>
	Web,

	/// <summary>The handler lives in Core/host (reopen the terminal, change the layout, …).</summary>
	Core,
}

/// <summary>Which connected host owns a command and its user-facing definition.</summary>
public enum CommandOwner {
	/// <summary>The selected or explicitly addressed backend owns the command.</summary>
	Backend,

	/// <summary>The local presentation host serving the current client owns the command.</summary>
	Client,
}

/// <summary>Which message-bus endpoint owns a backend Core command invocation.</summary>
public enum CommandScope {
	/// <summary>The invoking session owns the command.</summary>
	Session,

	/// <summary>The host catalog owns the command, including dormant-session lifecycle actions.</summary>
	Host,
}

/// <summary>
/// The outcome of running a command, returned to every caller (Claude over <c>runCommand</c>, and the web over
/// the <c>command-result</c> reply). <see cref="DataJson"/> carries an optional command-specific payload as raw
/// JSON, so a command can return a value (a query result, structured error detail), not just a message.
/// See <c>docs/specs/command-responses.md</c>.
/// </summary>
public readonly record struct CommandResult(bool Ok, string? Message, string? Error) {
	/// <summary>Optional command-specific result payload, raw JSON (an object); null when the command returns no data.</summary>
	public string? DataJson { get; init; }

	/// <summary>A successful run with no message.</summary>
	public static CommandResult Success() => new(true, null, null);

	/// <summary>A successful run carrying the human-readable confirmation <paramref name="message"/>.</summary>
	public static CommandResult Success(string? message) => new(true, message, null);

	/// <summary>A successful run carrying a confirmation <paramref name="message"/> and a raw-JSON <paramref name="dataJson"/> payload.</summary>
	public static CommandResult Success(string? message, string? dataJson) => new(true, message, null) { DataJson = dataJson };

	/// <summary>A failed run carrying the reason <paramref name="error"/>.</summary>
	public static CommandResult Failure(string error) => new(false, null, error);

	/// <summary>A failed run carrying the reason <paramref name="error"/> and a raw-JSON <paramref name="dataJson"/> payload (structured error detail).</summary>
	public static CommandResult Failure(string error, string? dataJson) => new(false, null, error) { DataJson = dataJson };
}

/// <summary>
/// A default keybinding declared by a command. <see cref="Key"/> uses the tinykeys-style <c>$mod</c> token
/// (Cmd on macOS, Ctrl elsewhere); <see cref="ArgsJson"/> carries per-binding arguments.
/// </summary>
public sealed record CommandKeybinding {
	/// <summary>The chord, e.g. <c>$mod+1</c> or <c>$mod+Shift+p</c>.</summary>
	public required string Key { get; init; }

	/// <summary>Optional raw-JSON argument object for this binding, e.g. <c>{"index":1}</c>.</summary>
	public string? ArgsJson { get; init; }

	/// <summary>
	/// Optional per-binding context-key guard overriding <see cref="CommandDefinition.When"/> for this chord
	/// only and, unlike it, not gating palette visibility — so a chord can be focus-scoped while the command
	/// stays in the palette. Null falls back to the command-level guard; an empty string explicitly leaves the
	/// chord unguarded. See <see cref="ResolvedKeybinding.When"/>.
	/// </summary>
	public string? When { get; init; }

	/// <summary>
	/// When true, an OS-level global hotkey: the host registers it with the OS so it fires even when Weavie is
	/// unfocused. The web keydown resolver ignores global bindings, so they never double-fire when focused.
	/// </summary>
	public bool Global { get; init; }
}

/// <summary>
/// A declared command: a named action Weavie can perform, and the single source of truth driving the MCP
/// tool surface, keybinding defaults, and the omnibar palette. See <c>docs/specs/commands.md</c>.
/// </summary>
public sealed record CommandDefinition {
	/// <summary>The stable, namespaced id, e.g. <c>weavie.diff.toggleLayout</c>. Unique within the registry.</summary>
	public required string Id { get; init; }

	/// <summary>Commands sharing this lane execute in FIFO order; defaults to <see cref="Id"/>.</summary>
	public string ExecutionLane => SharedExecutionLane ?? Id;

	internal string? SharedExecutionLane { get; init; }

	/// <summary>When true, an invocation naming a session <c>id</c> queues only behind work on that same session.</summary>
	internal bool LanePerSession { get; init; }

	/// <summary>The lane one invocation with <paramref name="argsJson"/> executes in.</summary>
	public string ExecutionLaneFor(string? argsJson) {
		if (!LanePerSession || argsJson is null) {
			return ExecutionLane;
		}

		using var args = JsonDocument.Parse(argsJson);
		return args.RootElement is { ValueKind: JsonValueKind.Object } root
			&& root.TryGetProperty("id", out var id)
			&& id.ValueKind == JsonValueKind.String
				? $"{ExecutionLane}\0{id.GetString()}"
				: ExecutionLane;
	}

	/// <summary>The palette label, e.g. "Toggle Diff: Inline / Side-by-Side".</summary>
	public required string Title { get; init; }

	/// <summary>Which world executes the handler.</summary>
	public required CommandLocation RunsIn { get; init; }

	/// <summary>What reaching the message deadline means; required on a Core-run command, absent on a Web-run one.</summary>
	public OperationSeverity? OnTimeout { get; init; }

	/// <summary>Which connected host owns execution, metadata, and keybindings.</summary>
	public CommandOwner Owner { get; init; }

	/// <summary>Whether the user's device must be running a packaged desktop.</summary>
	public bool DesktopOnly { get; init; }

	/// <summary>Which backend endpoint owns Core execution.</summary>
	public CommandScope Scope { get; init; }

	/// <summary>Optional palette grouping, e.g. "View", "Terminal", "Diff".</summary>
	public string? Category { get; init; }

	/// <summary>Human- and Claude-facing description (longer than <see cref="Title"/>).</summary>
	public string Description { get; init; } = string.Empty;

	/// <summary>Other phrasings of the action (e.g. "reopen terminal"), matched by palette search and reported by <c>describeCommand</c>.</summary>
	public IReadOnlyList<string> Aliases { get; init; } = [];

	/// <summary>Default keybinding(s); a user keybinding can override or unbind them.</summary>
	public IReadOnlyList<CommandKeybinding> DefaultKeybindings { get; init; } = [];

	/// <summary>Whether this command's keybindings may run while a modal owns keyboard input.</summary>
	public bool KeybindingsActiveInModal { get; init; }

	/// <summary>Whether this command appears in the omnibar command palette (false for keybinding-only commands).</summary>
	public bool ShowInPalette { get; init; } = true;

	/// <summary>
	/// A context-key expression gating keybinding activation and palette visibility (e.g.
	/// <c>terminalFocused &amp;&amp; !inputFocused</c>). Does <b>not</b> gate programmatic/MCP invocation.
	/// </summary>
	public string? When { get; init; }

	/// <summary>
	/// Optional raw-JSON Schema for the command's <c>args</c> (the <c>properties</c> map), surfaced in
	/// <c>describeCommand</c> so Claude knows the shape. Informational; coercion is lenient.
	/// </summary>
	public string? ArgsSchemaJson { get; init; }
}
