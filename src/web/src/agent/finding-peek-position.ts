const MARGIN = 8;
const GAP = 6;
/** The narrowest Quick peek sits beside a block at, and the narrowest a drag makes it. */
const MIN_WIDTH = 435;

type Side = "left" | "right";
/** The side a Quick peek beside a block drags from; `none` above or below, where it has no drag edge. */
export type PeekEdge = Side | "none";

/** `wanted`, or as much of it as fits, on the first of `sides` of `rect` with room for at least the minimum. */
function beside(rect: DOMRectReadOnly, wanted: number, sides: Side[]) {
  for (const side of sides) {
    const room =
      side === "right" ? innerWidth - MARGIN - GAP - rect.right : rect.left - GAP - MARGIN;
    if (room < MIN_WIDTH) continue;
    const width = Math.min(wanted, room);
    return { side, width, left: side === "right" ? rect.right + GAP : rect.left - GAP - width };
  }
  return null;
}

/** Widths a drag of the free edge beside a block may reach: from the minimum to the window's edge on that side. */
export function peekWidthLimit(panel: HTMLElement, edge: PeekEdge): (width: number) => number {
  const rect = panel.getBoundingClientRect();
  const room = edge === "left" ? rect.right - MARGIN : innerWidth - MARGIN - rect.left;
  return (width) => Math.min(room, Math.max(MIN_WIDTH, width));
}

/**
 * Sits beside the reply holding the citation, else beside the citation (or the Findings entry when the citation is
 * offscreen), else above or below it, using browser-reported layout. `width` is the width it wants; `setEdge` gets
 * the side it drags from.
 */
export function anchorFindingPeek(
  panel: HTMLElement,
  citation: HTMLElement,
  entry: HTMLElement,
  width: () => number,
  setEdge: (edge: PeekEdge) => void,
) {
  const reply = citation.closest(".agent-markdown")!;
  let atCitation = true;
  const anchor = () => (atCitation && citation.isConnected ? citation : entry);
  const bounds = new Map<Element, DOMRectReadOnly>();
  let size: ResizeObserverSize | undefined;
  panel.style.width = `${Math.min(width(), innerWidth - 2 * MARGIN)}px`;
  const place = () => {
    const rect = bounds.get(anchor());
    if (!rect || !size) return;
    const wanted = width();
    const block = anchor() === citation ? bounds.get(reply) : undefined;
    // Beside the reply only its roomier side can hold the minimum.
    const spot =
      (block &&
        beside(block, wanted, [block.left > innerWidth - block.right ? "left" : "right"])) ??
      beside(rect, wanted, ["right", "left"]);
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
      bounds.set(item.target, item.boundingClientRect);
      if (item.target === citation) atCitation = item.isIntersecting;
    }
    place();
  });
  const measure = () => {
    for (const element of [citation, reply, entry]) {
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
