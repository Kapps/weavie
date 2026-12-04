/** Fields whose text a drag moves through or selects. */
export const TEXT_FIELDS = "input, textarea, select, [contenteditable]";

/** Controls that take a touch themselves, so no pane gesture starts on them. */
export const TOUCH_CONTROLS = `button, a, ${TEXT_FIELDS}, summary, [role='button'], [role='link'], [role='menuitem'], [role='option']`;

/** How far a vertical scroller can still move toward its start; a bottom-origin one counts down from zero. */
export function roomAbove(
  scroller: { clientHeight: number; scrollHeight: number; scrollTop: number },
  bottomOrigin: boolean,
): number {
  return bottomOrigin
    ? scroller.scrollHeight - scroller.clientHeight + scroller.scrollTop
    : scroller.scrollTop;
}

/** Whether a sideways drag on `target` scrolls something between it and `boundary`, which then owns the drag. */
export function scrollsSideways(target: Element, boundary: Element): boolean {
  for (
    let element: Element | null = target;
    element !== null && element !== boundary;
    element = element.parentElement
  ) {
    const overflow = getComputedStyle(element).overflowX;
    if (
      (overflow === "auto" || overflow === "scroll") &&
      element.scrollWidth > element.clientWidth
    ) {
      return true;
    }
  }
  return false;
}
