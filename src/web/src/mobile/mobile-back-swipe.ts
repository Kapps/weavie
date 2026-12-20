import { BROWSER_EDGE_WIDTH } from "./browser-edge";
import { sidewaysTouchDrag } from "./sideways-drag";
import { scrollsSideways, TOUCH_CONTROLS } from "./touch-drag-owner";

// xterm owns the terminal body, so a terminal back swipe gets the strip just inside the browser's edge.
const TERMINAL_EDGE_LIMIT = BROWSER_EDGE_WIDTH + 32;

export interface MobileBackSwipeCallbacks {
  canStart: () => boolean;
  onCancel: () => void;
  onCommit: () => void;
  onProgress: (progress: number) => void;
  onStart: () => void;
}

/** Touch listeners for a rightward back gesture over pane chrome or non-interactive agent output. */
export function createMobileBackSwipe(callbacks: MobileBackSwipeCallbacks) {
  return sidewaysTouchDrag(
    {
      start(side) {
        if (side !== -1) return false;
        callbacks.onStart();
        return true;
      },
      move: (travel) => callbacks.onProgress(Math.min(1, travel / window.innerWidth)),
      end: (commit) => (commit ? callbacks.onCommit() : callbacks.onCancel()),
    },
    (target, x) => callbacks.canStart() && acceptsBackSwipe(target, x),
  );
}

function acceptsBackSwipe(target: Element, startX: number): boolean {
  const surface = target.closest(".agent-surface, .terminal-surface, .editor-surface");
  if (
    surface === null ||
    target.closest(
      `${TOUCH_CONTROLS}, [tabindex]:not([tabindex='-1'], .agent-transcript-scroller)`,
    ) !== null ||
    scrollsSideways(target, surface)
  ) {
    return false;
  }
  return (
    target.closest(".pane-head, .pane-tabs") !== null ||
    (startX <= TERMINAL_EDGE_LIMIT && target.closest(".terminal-surface") !== null) ||
    (target.closest(".agent-surface") !== null && target.closest("[data-agent-composer]") === null)
  );
}
