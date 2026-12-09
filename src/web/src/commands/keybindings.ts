// Resolves ordinary bindings in capture (ahead of xterm/Monaco), and floating dismissal in bubble (after local
// cancellation). Only a matching binding whose handler consumes the event prevents its default action.
// Single-chord matching only; multi-stroke sequences are not handled. The back/forward mouse buttons are
// bindable too (the MouseBack / MouseForward key tokens), resolved from mousedown the same way — with the one
// difference that those two buttons are always cancelled, matched or not, because the webview's default action
// (its own history navigation) would navigate the whole app away. See docs/specs/commands.md.

import { evaluateWhen } from "./context";
import {
  getActiveKeybindingEntries,
  onCommandsChanged,
  runForKeybindingFromCatalog,
} from "./registry";
import { CommandIds, type ResolvedKeybinding, windowZoomCommands } from "./types";

/** Whether the runtime is macOS — used to resolve `$mod` and platform-specific key handling. */
export const IS_MAC =
  /Mac|iP(hone|ad|od)/.test(navigator.platform) || /Mac/.test(navigator.userAgent);

interface Chord {
  mod: boolean;
  ctrl: boolean;
  shift: boolean;
  alt: boolean;
  meta: boolean;
  key: string;
}

// Maps each shifted punctuation glyph back to its base key. KeyboardEvent.key reports the shifted glyph
// ("}", not "]"), but specs use the base char and match Shift separately, so without this a Shift+symbol
// binding could never match. Letters fold via toLowerCase instead.
const SHIFTED_TO_BASE: Record<string, string> = {
  "~": "`",
  "!": "1",
  "@": "2",
  "#": "3",
  $: "4",
  "%": "5",
  "^": "6",
  "&": "7",
  "*": "8",
  "(": "9",
  ")": "0",
  _: "-",
  "+": "=",
  "{": "[",
  "}": "]",
  "|": "\\",
  ":": ";",
  '"': "'",
  "<": ",",
  ">": ".",
  "?": "/",
};

// macOS Option composes a character (Option+C types "ç"), so an Option chord there is read from its physical key,
// as Monaco does. Only on macOS: elsewhere AltGr arrives as Ctrl+Alt and must keep typing its character.
const CODE_TO_KEY: Record<string, string> = {
  Backquote: "`",
  Minus: "-",
  Equal: "=",
  BracketLeft: "[",
  BracketRight: "]",
  Backslash: "\\",
  Semicolon: ";",
  Quote: "'",
  Comma: ",",
  Period: ".",
  Slash: "/",
};

function eventKey(event: KeyboardEvent): string {
  const physical =
    IS_MAC && event.altKey
      ? (/^(?:Key|Digit)(.)$/.exec(event.code)?.[1]?.toLowerCase() ?? CODE_TO_KEY[event.code])
      : undefined;
  return physical ?? normalizeKey(event.key);
}

// Folds KeyboardEvent.key's long names ("ArrowUp", "Escape", " ") and spec tokens ("Up", "Esc", "Space")
// onto one canonical token so e.g. "$mod+Up" matches a real Ctrl+ArrowUp keydown.
function normalizeKey(key: string): string {
  const k = key.toLowerCase();
  switch (k) {
    case "arrowup":
      return "up";
    case "arrowdown":
      return "down";
    case "arrowleft":
      return "left";
    case "arrowright":
      return "right";
    case "escape":
      return "esc";
    // GTK/WebKit exposes Shift+Tab with its X11 keysym name. Shift remains in event.shiftKey, so fold only
    // the key token and let the normal modifier matcher distinguish Tab from Shift+Tab.
    case "iso_left_tab":
      return "tab";
    case " ":
    case "spacebar":
      return "space";
    default:
      return SHIFTED_TO_BASE[k] ?? k;
  }
}

function parseChord(spec: string): Chord {
  const chord: Chord = { mod: false, ctrl: false, shift: false, alt: false, meta: false, key: "" };
  for (const part of spec
    .split("+")
    .map((p) => p.trim())
    .filter((p) => p.length > 0)) {
    switch (part.toLowerCase()) {
      case "$mod":
      case "mod":
        chord.mod = true;
        break;
      case "ctrl":
      case "control":
        chord.ctrl = true;
        break;
      case "shift":
        chord.shift = true;
        break;
      case "alt":
      case "option":
        chord.alt = true;
        break;
      case "meta":
      case "cmd":
      case "command":
      case "win":
      case "super":
        chord.meta = true;
        break;
      default:
        chord.key = normalizeKey(part);
    }
  }
  return chord;
}

// The bindable mouse buttons, by normalized key token → MouseEvent.button. Only back/forward: the primary
// buttons belong to the panes (click, selection, context menus), so they are not offered as chord tokens.
const MOUSE_BUTTONS: Record<string, number> = {
  mouseback: 3,
  mouseforward: 4,
};

function modifiersMatch(chord: Chord, event: KeyboardEvent | MouseEvent): boolean {
  const wantCtrl = chord.ctrl || (chord.mod && !IS_MAC);
  const wantMeta = chord.meta || (chord.mod && IS_MAC);
  return (
    event.ctrlKey === wantCtrl &&
    event.metaKey === wantMeta &&
    event.shiftKey === chord.shift &&
    event.altKey === chord.alt
  );
}

function matches(chord: Chord, event: KeyboardEvent): boolean {
  if (chord.key === "") {
    return false; // modifiers-only binding never matches a keydown
  }
  return modifiersMatch(chord, event) && eventKey(event) === chord.key;
}

function bindingEnabled(binding: ResolvedKeybinding): boolean {
  return (
    evaluateWhen(binding.when) && (!evaluateWhen("modalOpen") || binding.activeInModal === true)
  );
}

let compiled: {
  catalogBackendId: string;
  chord: Chord;
  binding: ResolvedKeybinding;
}[] = [];

// Escape-style closers run after the target (including Monaco's own widgets) has had its chance to cancel.
const DISMISSALS = new Set<string>([CommandIds.closeFloatingPanel, CommandIds.reviewHintsClose]);

const isGuarded = (binding: ResolvedKeybinding): boolean => (binding.when ?? "").trim() !== "";

function rebuild(accepts: (command: string) => boolean): void {
  // Skip global bindings: the host registers them with the OS, so resolving them here too would double-fire
  // them while Weavie is focused.
  const entries = getActiveKeybindingEntries()
    .filter(({ binding }) => binding.global !== true && accepts(binding.command))
    .map(({ catalogBackendId, binding }) => ({
      catalogBackendId,
      chord: parseChord(binding.key),
      binding,
    }));
  // A guarded binding is the narrower claim on a chord, so it gets the key first (resolution runs backwards)
  // and an unguarded one catches it when that command declines — Ctrl+Tab cycles editor tabs while the editor
  // holds focus, and sessions once it has no tab to step to. Partitioning is stable, so user bindings still
  // win over defaults within each half.
  compiled = [
    ...entries.filter(({ binding }) => !isGuarded(binding)),
    ...entries.filter(({ binding }) => isGuarded(binding)),
  ];
}

export const isWindowZoomCommand = (id: string): boolean => windowZoomCommands.has(id);

function isBrowserZoomKey(event: KeyboardEvent): boolean {
  if (!(IS_MAC ? event.metaKey && !event.ctrlKey : event.ctrlKey && !event.metaKey) || event.altKey)
    return false;
  const key = event.key;
  return (
    (key === "+" || (!event.shiftKey && (key === "=" || key === "-" || key === "0"))) &&
    evaluateWhen("browserShell")
  );
}

let keyCapture: ((event: KeyboardEvent) => void) | null = null;

/**
 * Gives every keydown to `handler` before any binding, and to nothing else, until the returned release runs: for a
 * surface that takes the whole keyboard while it runs, such as a card playing one word at a time.
 */
export function captureKeys(handler: (event: KeyboardEvent) => void): () => void {
  keyCapture = handler;
  return () => {
    if (keyCapture === handler) keyCapture = null;
  };
}

/** Installs command resolution and post-control floating dismissal; returns a teardown function. */
export function installKeybindings(): () => void {
  return installPageKeybindings(() => true);
}

/** Installs the bindings offered by this page (the welcome window has no workspace commands). */
export function installPageKeybindings(accepts: (command: string) => boolean): () => void {
  const refresh = (): void => rebuild(accepts);
  refresh();
  const offChanged = onCommandsChanged(refresh);

  const resolveKeyDown = (event: KeyboardEvent, dismissal: boolean): void => {
    if (event.isComposing || event.defaultPrevented) {
      return;
    }
    // Last-match-first so a user binding wins over a default for the same key.
    for (let i = compiled.length - 1; i >= 0; i--) {
      const entry = compiled[i];
      if (entry === undefined) {
        continue;
      }
      const { catalogBackendId, chord, binding } = entry;
      if (DISMISSALS.has(binding.command) !== dismissal) continue;
      if (keyCapture !== null && !isWindowZoomCommand(binding.command)) continue;
      if (!matches(chord, event) || !bindingEnabled(binding)) {
        continue;
      }
      if (runForKeybindingFromCatalog(catalogBackendId, binding.command, binding.args)) {
        event.preventDefault();
        if (dismissal) event.stopImmediatePropagation();
        else event.stopPropagation();
        return;
      }
      // The command declined (e.g. no pane at that index) — let the keystroke fall through.
    }
    if (!dismissal && isBrowserZoomKey(event)) {
      // Preserve the browser default while keeping Monaco and the terminal from consuming the chord.
      event.stopImmediatePropagation();
    } else if (keyCapture !== null && !dismissal) {
      event.preventDefault();
      event.stopImmediatePropagation();
      keyCapture(event);
    }
  };
  const onKeyDown = (event: KeyboardEvent): void => resolveKeyDown(event, false);
  // Target handlers (including Monaco) own cancellation before a floating surface owns dismissal.
  const onDismiss = (event: KeyboardEvent): void => resolveKeyDown(event, true);

  // The back/forward mouse buttons fire mousedown/mouseup/auxclick; cancelling all three stops whichever
  // phase an engine would navigate on. Unlike keydown, they're cancelled even when no binding consumes the
  // press — falling through would let the webview's own history navigation replace the app.
  const suppressNavButtons = (event: MouseEvent): boolean => {
    if (event.button !== MOUSE_BUTTONS.mouseback && event.button !== MOUSE_BUTTONS.mouseforward) {
      return false;
    }
    event.preventDefault();
    event.stopPropagation();
    return true;
  };
  const onMouseDown = (event: MouseEvent): void => {
    if (!suppressNavButtons(event)) {
      return;
    }
    // Last-match-first, like keydown, so a user binding wins over a default for the same button.
    for (let i = compiled.length - 1; i >= 0; i--) {
      const entry = compiled[i];
      if (entry === undefined || MOUSE_BUTTONS[entry.chord.key] !== event.button) {
        continue;
      }
      if (!modifiersMatch(entry.chord, event) || !bindingEnabled(entry.binding)) {
        continue;
      }
      if (
        runForKeybindingFromCatalog(
          entry.catalogBackendId,
          entry.binding.command,
          entry.binding.args,
        )
      ) {
        return;
      }
    }
  };

  window.addEventListener("keydown", onDismiss);
  window.addEventListener("keydown", onKeyDown, { capture: true });
  window.addEventListener("mousedown", onMouseDown, { capture: true });
  window.addEventListener("mouseup", suppressNavButtons, { capture: true });
  window.addEventListener("auxclick", suppressNavButtons, { capture: true });
  return () => {
    window.removeEventListener("keydown", onDismiss);
    window.removeEventListener("keydown", onKeyDown, { capture: true });
    window.removeEventListener("mousedown", onMouseDown, { capture: true });
    window.removeEventListener("mouseup", suppressNavButtons, { capture: true });
    window.removeEventListener("auxclick", suppressNavButtons, { capture: true });
    offChanged();
  };
}

/** Formats a raw key spec for display, e.g. "$mod+Shift+p" → "Ctrl+Shift+P" (or "⌘+Shift+P" on macOS). */
export function formatKey(spec: string): string {
  const parts = spec.split("+").map((part) => {
    const lower = part.trim().toLowerCase();
    if (lower === "$mod" || lower === "mod") {
      return IS_MAC ? "⌘" : "Ctrl";
    }
    if (lower === "ctrl" || lower === "control") {
      return IS_MAC ? "⌃" : "Ctrl";
    }
    if (lower === "mouseback") {
      return "MouseBack";
    }
    if (lower === "mouseforward") {
      return "MouseForward";
    }
    if (lower.length === 1) {
      return lower.toUpperCase();
    }
    return part.charAt(0).toUpperCase() + part.slice(1);
  });
  // "ctrl+$mod" collapses to a single Ctrl on Win/Linux, where $mod resolves to Ctrl.
  return parts.filter((part, i) => parts.indexOf(part) === i).join("+");
}
