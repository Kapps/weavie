import { startsOnBrowserEdge } from "./browser-edge";

/** How far a touch travels before it commits to being a swipe. */
export const SWIPE_INTENT_DISTANCE = 12;
const COMMIT_DISTANCE = 48;
const HORIZONTAL_DOMINANCE = 1.5;

/** Where a sideways drag heads: 1 leftward, to what follows; -1 rightward, to what precedes. */
export type SwipeSide = 1 | -1;

interface Point {
  x: number;
  y: number;
}

/** What follows one finger's sideways drag. A drag keeps the side it set off toward. */
export interface SidewaysDrag {
  /** The drag set off toward `side`; false refuses it. */
  start(side: SwipeSide): boolean;
  /** How far the finger now is toward its side, in pixels, never negative. */
  move(travel: number): void;
  /** The drag ended: `commit` when it was released far enough toward its side. */
  end(commit: boolean): void;
}

/** Follows one finger from the points a surface's own events report, telling `drag` once it is a sideways drag. */
export function trackSidewaysDrag(drag: SidewaysDrag) {
  let origin: Point | null = null;
  let side: SwipeSide | null = null;

  const cancel = (): void => {
    const begun = side !== null;
    origin = null;
    side = null;
    if (begun) drag.end(false);
  };
  /**
   * The finger moved, `alone` unless another finger is down; a move that is not `cancelable` is one the browser
   * already scrolls with. True while the drag owns the finger.
   */
  const move = (point: Point, alone: boolean, cancelable: boolean): boolean => {
    if (origin === null) return false;
    const dx = point.x - origin.x;
    const dy = point.y - origin.y;
    const setsOff = side === null && Math.max(Math.abs(dx), Math.abs(dy)) >= SWIPE_INTENT_DISTANCE;
    if (!alone || ((side !== null || setsOff) && !cancelable)) {
      cancel();
      return false;
    }
    if (side === null) {
      if (!setsOff) return false;
      const toward = dx < 0 ? 1 : -1;
      if (Math.abs(dx) <= Math.abs(dy) * HORIZONTAL_DOMINANCE || !drag.start(toward)) {
        origin = null;
        return false;
      }
      side = toward;
    }
    drag.move(Math.max(0, -side * dx));
    return true;
  };
  return {
    /** A finger went down at `point`, or where no drag may begin; the browser keeps its history edges. */
    down(point: Point | null): void {
      cancel();
      origin = point !== null && !startsOnBrowserEdge(point.x) ? point : null;
    },
    move,
    /** The finger lifted at `point`. A lift starts no drag: only a move does. */
    up(point: Point): void {
      const from = origin;
      if (from === null || side === null || !move(point, true, true)) {
        origin = null;
        return;
      }
      const dx = point.x - from.x;
      const commit =
        -side * dx >= COMMIT_DISTANCE &&
        Math.abs(dx) > Math.abs(point.y - from.y) * HORIZONTAL_DOMINANCE;
      origin = null;
      side = null;
      drag.end(commit);
    },
    cancel,
  };
}

const at = (touch: Touch): Point => ({ x: touch.clientX, y: touch.clientY });

/**
 * A `touchstart` listener that follows a one-finger sideways drag begun where `accepts` lets one begin. The rest of
 * the touch is heard on the element it began on, which the browser keeps sending it to even once that element has
 * left the page.
 */
export function sidewaysTouchDrag(
  drag: SidewaysDrag,
  accepts: (target: Element, x: number) => boolean,
) {
  const tracker = trackSidewaysDrag(drag);
  let touching = new AbortController();
  return {
    touchstart(event: TouchEvent): void {
      touching.abort();
      const touch = event.touches[0];
      const target = event.target;
      const begins =
        event.touches.length === 1 &&
        touch !== undefined &&
        target instanceof Element &&
        accepts(target, touch.clientX);
      tracker.down(begins ? at(touch) : null);
      if (!begins) return;
      touching = new AbortController();
      const { signal } = touching;
      const until = (type: string, heard: (event: TouchEvent) => void): void =>
        target.addEventListener(type, heard as EventListener, { passive: false, signal });
      until("touchmove", (moved) => {
        const now = moved.touches[0];
        if (
          now !== undefined &&
          tracker.move(at(now), moved.touches.length === 1, moved.cancelable)
        )
          moved.preventDefault();
      });
      until("touchend", (ended) => {
        const last = ended.changedTouches[0];
        if (last === undefined || ended.touches.length > 0) tracker.cancel();
        else tracker.up(at(last));
        touching.abort();
      });
      until("touchcancel", () => {
        tracker.cancel();
        touching.abort();
      });
    },
    /** Ends the drag in progress, if one is, without committing it. */
    cancel(): void {
      touching.abort();
      tracker.cancel();
    },
  };
}
