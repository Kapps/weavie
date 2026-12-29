import type { PeekAnchor } from "./finding-readers";

const MARGIN = 8;
const GAP = 6;
/** The narrowest Quick peek sits beside its anchor at, and the narrowest a drag makes it. */
const MIN_WIDTH = 435;

/** The side a Quick peek beside its anchor drags from; `none` above or below, where it has no drag edge. */
export type PeekEdge = "left" | "right" | "none";

/** `wanted`, or as much of it as fits, on the roomier side of `rect`; null when that lacks room for the minimum. */
function beside(rect: DOMRectReadOnly, wanted: number) {
  const right = innerWidth - rect.right;
  const room = Math.max(right, rect.left) - GAP - MARGIN;
  if (room < MIN_WIDTH) return null;
  const width = Math.min(wanted, room);
  return right >= rect.left
    ? { side: "right" as const, width, left: rect.right + GAP }
    : { side: "left" as const, width, left: rect.left - GAP - width };
}

/** Widths a drag of the free edge may reach: from the minimum to the window's edge on that side. */
export function peekWidthLimit(panel: HTMLElement, edge: PeekEdge): (width: number) => number {
  const rect = panel.getBoundingClientRect();
  const room = edge === "left" ? rect.right - MARGIN : innerWidth - MARGIN - rect.left;
  return (width) => Math.min(room, Math.max(MIN_WIDTH, width));
}

/**
 * Sits beside the click on the citation, or the part of it in view when a key opened it (or the Findings entry when
 * the citation is offscreen), else above or below it, using browser-reported layout. Its place holds as a table
 * scrolls the citation sideways. `width` is the width it wants; `setEdge` gets the side it drags from.
 */
export function anchorFindingPeek(
  panel: HTMLElement,
  { citation, clicked }: PeekAnchor,
  entry: HTMLElement,
  width: () => number,
  setEdge: (edge: PeekEdge) => void,
) {
  let atCitation = true;
  const anchor = () => (atCitation && citation.isConnected ? citation : entry);
  // Following the citation as its table scrolls would slide the peek under the mouse, where it takes the wheel.
  const frame = citation.closest("table") ?? citation;
  const openedAt = frame.scrollLeft;
  const seen = new Map<Element, IntersectionObserverEntry>();
  let cited: DOMRect | undefined;
  let size: ResizeObserverSize | undefined;
  panel.style.width = `${Math.min(width(), innerWidth - 2 * MARGIN)}px`;
  const place = () => {
    const rect = anchor() === citation ? cited : seen.get(entry)?.boundingClientRect;
    if (!rect || !size) return;
    const wanted = width();
    const spot = beside(rect, wanted);
    const above = rect.top - GAP - MARGIN;
    const below = innerHeight - MARGIN - GAP - rect.bottom;
    const available = spot ? innerHeight - 2 * MARGIN : Math.max(above, below);
    const height = Math.min(size.blockSize, available);
    const across = Math.min(wanted, innerWidth - 2 * MARGIN);
    setEdge(spot?.side ?? "none");
    panel.style.width = `${spot?.width ?? across}px`;
    panel.style.maxHeight = `min(550px, ${Math.max(0, available)}px)`;
    panel.style.left = `${spot?.left ?? Math.max(MARGIN, Math.min(rect.left, innerWidth - MARGIN - across))}px`;
    panel.style.top = `${spot ? Math.max(MARGIN, Math.min(rect.top, innerHeight - MARGIN - height)) : above >= below ? rect.top - GAP - height : rect.bottom + GAP}px`;
  };
  const geometry = new IntersectionObserver((entries) => {
    for (const item of entries) seen.set(item.target, item);
    const view = seen.get(frame)!;
    const link = seen.get(citation)!.boundingClientRect;
    const { left, right, top, bottom } = view.intersectionRect;
    atCitation = view.isIntersecting && link.bottom >= top && link.top <= bottom;
    // A table given more room scrolls itself back: the peek follows the citation then.
    const held = frame.scrollLeft - Math.min(openedAt, frame.scrollWidth - frame.clientWidth);
    const at = (along: number) =>
      Math.max(left, Math.min(right, link.left + held + along * link.width));
    const start = at(clicked ?? 0);
    cited = new DOMRect(start, link.top, at(clicked ?? 1) - start, link.height);
    place();
  });
  const measure = () => {
    for (const element of [citation, frame, entry]) {
      geometry.unobserve(element);
      geometry.observe(element);
    }
  };
  const resize = new ResizeObserver((entries) => {
    for (const item of entries) {
      if (item.target === panel) size = item.borderBoxSize[0];
    }
    measure();
  });
  resize.observe(panel);
  resize.observe(citation);
  const extent = citation.closest(".agent-transcript-extent");
  if (extent) resize.observe(extent);
  const ancestors = new Set<EventTarget>([window]);
  for (const element of [citation, entry]) {
    for (let ancestor = element.parentElement; ancestor; ancestor = ancestor.parentElement)
      ancestors.add(ancestor);
  }
  for (const ancestor of ancestors) ancestor.addEventListener("scroll", measure, { passive: true });
  window.addEventListener("resize", measure);
  measure();
  return {
    anchor,
    place,
    dispose() {
      resize.disconnect();
      geometry.disconnect();
      for (const ancestor of ancestors) ancestor.removeEventListener("scroll", measure);
      window.removeEventListener("resize", measure);
    },
  };
}
