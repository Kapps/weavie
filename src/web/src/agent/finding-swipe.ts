import { startsOnBrowserEdge } from "../mobile/browser-edge";
import {
  HORIZONTAL_DOMINANCE,
  SWIPE_INTENT_DISTANCE,
  SWIPE_MIN_DISTANCE,
} from "../mobile/mobile-back-swipe";
import { scrollsSideways, TEXT_FIELDS } from "../mobile/touch-drag-owner";
import { pressSpent } from "./word-player";

/** A one-finger sideways swipe on `card` steps its findings: leftward to the next, rightward to the previous. */
export function installFindingSwipe(card: HTMLElement, step: (direction: 1 | -1) => void): void {
  let start: { x: number; y: number } | null = null;
  let sideways = false;
  const travel = (touch: Touch, from: { x: number; y: number }) => {
    const dx = touch.clientX - from.x;
    const dy = touch.clientY - from.y;
    return { dx, dy, sideways: Math.abs(dx) > Math.abs(dy) * HORIZONTAL_DOMINANCE };
  };
  card.addEventListener(
    "touchstart",
    (event) => {
      const touch = event.touches[0]!;
      const target = event.target as Element;
      sideways = false;
      // The browser's history edges, a sideways scroller and a text field own their drags; a second finger ends one.
      start =
        event.touches.length === 1 &&
        !pressSpent() &&
        !startsOnBrowserEdge(touch.clientX) &&
        target.closest(TEXT_FIELDS) === null &&
        !scrollsSideways(target, card)
          ? { x: touch.clientX, y: touch.clientY }
          : null;
    },
    { passive: true },
  );
  card.addEventListener(
    "touchmove",
    (event) => {
      if (start === null) return;
      const moved = travel(event.touches[0]!, start);
      const committing =
        !sideways && Math.max(Math.abs(moved.dx), Math.abs(moved.dy)) >= SWIPE_INTENT_DISTANCE;
      // A second finger, a drag that sets off vertically, or one the browser already scrolls with, is not a swipe.
      if (event.touches.length !== 1 || (committing && !(moved.sideways && event.cancelable))) {
        start = null;
        return;
      }
      sideways ||= committing;
      if (sideways && event.cancelable) event.preventDefault();
    },
    { passive: false },
  );
  card.addEventListener("touchend", (event) => {
    const from = start;
    start = null;
    if (from === null || !sideways || event.touches.length > 0) return;
    const moved = travel(event.changedTouches[0]!, from);
    // A drag that selected words in the card was a selection.
    const selection = window.getSelection();
    if (
      Math.abs(moved.dx) >= SWIPE_MIN_DISTANCE &&
      moved.sideways &&
      (selection === null || selection.isCollapsed || !card.contains(selection.anchorNode))
    )
      step(moved.dx < 0 ? 1 : -1);
  });
  card.addEventListener("touchcancel", () => {
    start = null;
  });
}
