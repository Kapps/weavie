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
 * Sits beside the click on the citation, kept to the part in view, or the whole citation when a key opened it (or
 * the Findings entry when the citation is offscreen), else above or below it, using browser-reported layout. `width`
 * is the width it wants; `setEdge` gets the side it drags from.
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
  const bounds = new Map<Element, DOMRectReadOnly>();
  let size: ResizeObserverSize | undefined;
  panel.style.width = `${Math.min(width(), innerWidth - 2 * MARGIN)}px`;
  const place = () => {
    const rect = bounds.get(anchor());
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
    for (const item of entries) {
      let rect = item.boundingClientRect;
      if (item.target === citation) {
        atCitation = item.isIntersecting;
        if (clicked !== null) {
          const { left, right } = item.intersectionRect;
          const x = Math.max(left, Math.min(right, rect.left + clicked * rect.width));
          rect = new DOMRect(x, rect.top, 0, rect.height);
        }
      }
      bounds.set(item.target, rect);
    }
    place();
  });
  const measure = () => {
    for (const element of [citation, entry]) {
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
