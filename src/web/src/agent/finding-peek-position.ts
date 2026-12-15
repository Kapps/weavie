/** Follows the citation (or the Findings entry when offscreen) using browser-reported layout. */
export function anchorFindingPeek(panel: HTMLElement, citation: HTMLElement, entry: HTMLElement) {
  let atCitation = true;
  const anchor = () => (atCitation && citation.isConnected ? citation : entry);
  const bounds = new Map<Element, DOMRectReadOnly>();
  let size: ResizeObserverSize | undefined;
  const place = () => {
    const rect = bounds.get(anchor());
    if (!rect || !size) return;
    const margin = 8;
    const gap = 6;
    const width = size.inlineSize;
    const right = rect.right + gap;
    const left = rect.left - width - gap;
    const fitsRight = right + width <= innerWidth - margin;
    const beside = fitsRight || left >= margin;
    const above = rect.top - gap - margin;
    const below = innerHeight - margin - gap - rect.bottom;
    const available = beside ? innerHeight - 2 * margin : Math.max(above, below);
    const height = Math.min(size.blockSize, available);
    panel.style.maxHeight = `min(550px, ${Math.max(0, available)}px)`;
    panel.style.left = `${beside ? (fitsRight ? right : left) : Math.max(margin, Math.min(rect.left, innerWidth - margin - width))}px`;
    panel.style.top = `${beside ? Math.max(margin, Math.min(rect.top, innerHeight - margin - height)) : above >= below ? rect.top - gap - height : rect.bottom + gap}px`;
  };
  const geometry = new IntersectionObserver((entries) => {
    for (const item of entries) {
      bounds.set(item.target, item.boundingClientRect);
      if (item.target === citation) atCitation = item.isIntersecting;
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
    dispose() {
      resize.disconnect();
      geometry.disconnect();
      for (const ancestor of ancestors) ancestor.removeEventListener("scroll", measure);
      window.removeEventListener("resize", measure);
    },
  };
}
