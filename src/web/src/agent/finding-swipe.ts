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
  /** The finger lifted and the card is about to slide to the finding on `side`, changing height as it goes. */
  land(side: SwipeSide): void;
  /** The slide ended: the card shows the finding on `side`, or with 0 the one it began on. */
  settle(side: SwipeSide | 0): void;
}

/**
 * A one-finger sideways swipe on `card` steps its findings, leftward to the next and rightward to the previous. The
 * card's tracks follow the finger with the neighbouring finding beside them, and on release slide the rest of the way,
 * taking the height of the finding they land on. The function returned drops a swipe in progress without stepping.
 */
export function installFindingSwipe(card: HTMLElement, pager: FindingPager): () => void {
  let side: SwipeSide = 1;
  let beside = false;
  let offset = 0;
  let finish: ((step: boolean) => void) | null = null;

  const settle = (to: SwipeSide | 0): void => {
    if (to !== 0) pager.land(to);
    const tracks = [...card.querySelectorAll<HTMLElement>(".agent-finding-track")];
    const slides = tracks.map((track) => {
      // The card takes the height of the finding it lands on as it slides, so nothing jumps when it steps.
      const height = (of: Element | null) => of?.getBoundingClientRect().height;
      const from = height(track)!;
      const landing =
        to === 0 ? null : track.querySelector(":scope > .agent-finding-page[data-side]");
      return track.animate(
        {
          transform: [`translateX(${offset}px)`, `translateX(${-to * 100}%)`],
          height: [`${from}px`, `${height(landing) ?? from}px`],
        },
        { duration: reducedMotion() ? 0 : SETTLE_MS, easing: "ease-out", fill: "forwards" },
      );
    });
    const done = (step: boolean): void => {
      if (finish !== done) return;
      finish = null;
      pager.settle(step ? to : 0);
      delete card.dataset.swiping;
      for (const slide of slides) slide.cancel();
    };
    finish = done;
    const landed = (): void => done(true);
    void Promise.all(slides.map((slide) => slide.finished)).then(landed, landed);
  };
  const touch = sidewaysTouchDrag(
    {
      start(toward) {
        // A swipe begun during a slide starts from the finding the slide was going to.
        finish?.(true);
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
    // A press spent on stopping playback, a text field, a table or chart and a sideways scroller keep their drags.
    (target) =>
      !pressSpent() && target.closest(DRAG_OWNERS) === null && !scrollsSideways(target, card),
  );
  card.addEventListener("touchstart", touch.touchstart, { passive: true });
  return () => {
    touch.cancel();
    finish?.(false);
  };
}
