import { type SwipeSide, sidewaysTouchDrag } from "../mobile/sideways-drag";
import { scrollsSideways, TEXT_FIELDS } from "../mobile/touch-drag-owner";
import { reducedMotion } from "../motion";
import { pressSpent } from "./word-player";

// A table selects cells and a chart brushes a range with the drags that start on them.
const DRAG_OWNERS = `${TEXT_FIELDS}, .agent-block-content`;
const SETTLE_MS = 180;
// How much of the finger's travel the content gives where there is no finding to swipe to.
const EDGE_RESISTANCE = 1 / 3;

/** What a swipe asks of the card it is on. */
export interface FindingPager {
  /** Draws the finding on `side` of the shown one beside it, and says whether there is one. */
  peek(side: SwipeSide): boolean;
  /**
   * The finger lifted far enough: the card shows the finding on `side` from now on, and draws the one it left
   * beside it, on the other side, until `rest`.
   */
  land(side: SwipeSide): void;
  /** The slide ended: the card draws its shown finding alone. */
  rest(): void;
}

/**
 * A one-finger sideways swipe on `card` steps its findings, leftward to the next and rightward to the previous. The
 * card's tracks follow the finger with the neighbouring finding beside them. The card steps as the finger lifts; the
 * slide that follows only draws the rest of the way, and the height changing. The function returned ends a swipe in
 * progress where it stands.
 */
export function installFindingSwipe(card: HTMLElement, pager: FindingPager): () => void {
  let side: SwipeSide = 1;
  let beside = false;
  let offset = 0;
  let finish: (() => void) | null = null;

  const settle = (to: SwipeSide | 0): void => {
    const tracks = (): HTMLElement[] => [
      ...card.querySelectorAll<HTMLElement>(".agent-finding-track"),
    ];
    const left = new Map(tracks().map((track) => [track, track.getBoundingClientRect()]));
    if (to !== 0) pager.land(to);
    card.style.setProperty("--finding-swipe", "0px");
    const slides = tracks().map((track) => {
      const now = track.getBoundingClientRect();
      // A track the landing opened was nothing before it. The page landed on was one track-width to the side.
      const before = left.get(track) ?? { height: 0 };
      return track.animate(
        {
          transform: [`translateX(${offset + to * now.width}px)`, "translateX(0)"],
          height: [`${before.height}px`, `${now.height}px`],
        },
        { duration: reducedMotion() ? 0 : SETTLE_MS, easing: "ease-out" },
      );
    });
    const done = (): void => {
      if (finish !== done) return;
      finish = null;
      pager.rest();
      delete card.dataset.swiping;
      for (const slide of slides) slide.cancel();
    };
    finish = done;
    void Promise.all(slides.map((slide) => slide.finished)).then(done, done);
  };
  const touch = sidewaysTouchDrag(
    {
      start(toward) {
        side = toward;
        beside = pager.peek(toward);
        card.dataset.swiping = "";
        return true;
      },
      move(travel) {
        offset = -side * travel * (beside ? 1 : EDGE_RESISTANCE);
        card.style.setProperty("--finding-swipe", `${offset}px`);
      },
      end(commit) {
        // A drag that selected words in the card was a selection.
        const selection = window.getSelection();
        const selected =
          selection !== null && !selection.isCollapsed && card.contains(selection.anchorNode);
        settle(commit && beside && !selected ? side : 0);
      },
    },
    // A slide owns the card until it lands. A press spent on stopping playback, a text field, a table or chart and
    // a sideways scroller keep their drags.
    (target) =>
      finish === null &&
      !pressSpent() &&
      target.closest(DRAG_OWNERS) === null &&
      !scrollsSideways(target, card),
  );
  card.addEventListener("touchstart", touch.touchstart, { passive: true });
  return () => {
    touch.cancel();
    finish?.();
  };
}
