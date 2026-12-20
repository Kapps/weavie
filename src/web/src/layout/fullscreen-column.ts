import { createSignal, onCleanup } from "solid-js";
import { fullscreenWidth, setFullscreenWidth } from "../chrome/rail-state";
import { createResizeDrag } from "../chrome/resize-drag";
import { currentEditorOptions, onEditorOptionsChanged } from "../editor-options";

const MIN_WIDTH = 480;
// Mirrors RailStateStore.FillFullscreenWidth: fill the pane area at any window size.
const FILL_WIDTH = 0;
const FILL_SNAP = 16;

/** Live fullscreen alignment and resizing, with geometry measured only at pointer down. */
export function createFullscreenColumn(): {
  centerOnWindow: () => boolean;
  style: () => string;
  start: (event: PointerEvent) => void;
} {
  const [center, setCenter] = createSignal(currentEditorOptions().fullscreenCenter);
  onCleanup(onEditorOptionsChanged((options) => setCenter(options.fullscreenCenter)));
  const drag = createResizeDrag({
    saved: fullscreenWidth,
    save: setFullscreenWidth,
    measure: (start) => {
      const handle = start.currentTarget as HTMLElement;
      const area = handle.parentElement!.getBoundingClientRect();
      const column = handle.parentElement!.querySelector(".layout-root")!.getBoundingClientRect();
      const saved = fullscreenWidth();
      const left = handle.classList.contains("left");
      const midpoint = center() === "window" ? window.innerWidth / 2 : area.left + area.width / 2;
      const limit = 2 * (midpoint - area.left);
      // Fill can have a different center. Follow the edge being dragged back in.
      const startWidth = 2 * (left ? midpoint - column.left : column.right - midpoint);
      return (move) => {
        const delta = left ? start.clientX - move.clientX : move.clientX - start.clientX;
        if (delta === 0) return saved;
        const gap = left ? move.clientX - area.left : area.right - move.clientX;
        if (delta > 0 && gap <= FILL_SNAP) return FILL_WIDTH;
        const next = startWidth + 2 * delta;
        if (limit <= MIN_WIDTH) return saved === FILL_WIDTH ? MIN_WIDTH : saved;
        if (next >= limit && column.width >= limit) return saved;
        return Math.max(MIN_WIDTH, Math.min(next, limit));
      };
    },
  });
  return {
    centerOnWindow: () => center() === "window" && drag.size() !== FILL_WIDTH,
    style: () => `--fullscreen-width:${drag.size() === FILL_WIDTH ? "100%" : `${drag.size()}px`}`,
    start: drag.start,
  };
}
