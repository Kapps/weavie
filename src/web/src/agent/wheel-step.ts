import { onCleanup } from "solid-js";
import { currentEditorOptions } from "../editor-options";

// Chromium's keyboard steps: a line is 40px and a page keeps at most 40px of overlap.
export const lineStep = 40;

/** The longest step that keeps part of a `viewport`-tall view on screen. */
export const pageStep = (viewport: number): number =>
  Math.max(viewport * 0.875, viewport - lineStep);

/** A wheel event's vertical distance in pixels, given the pixels in one line and one page. */
export const wheelPixels = (event: WheelEvent, line: number, page: number): number =>
  event.deltaY *
  (event.deltaMode === WheelEvent.DOM_DELTA_LINE
    ? line
    : event.deltaMode === WheelEvent.DOM_DELTA_PAGE
      ? page
      : 1);

/** Whether a vertical wheel handler leaves this event to the browser: handled, modified, or not vertical. */
export const wheelIgnored = (event: WheelEvent): boolean =>
  event.defaultPrevented ||
  !event.cancelable ||
  event.ctrlKey ||
  event.metaKey ||
  event.shiftKey ||
  event.deltaY === 0 ||
  Math.abs(event.deltaX) > Math.abs(event.deltaY);

/** Caps one wheel notch over scroller `element` at a page of what it shows, so no row passes unseen. */
export function limitWheelStep(element: HTMLElement): void {
  const wheel = (event: WheelEvent): void => {
    if (wheelIgnored(event)) return;
    const { scrollTop, clientHeight, scrollHeight } = element;
    const canScroll = event.deltaY < 0 ? scrollTop > 0 : scrollTop + clientHeight < scrollHeight;
    if (!canScroll) return;
    const style = getComputedStyle(element);
    const padding =
      (parseFloat(style.scrollPaddingTop) || 0) + (parseFloat(style.scrollPaddingBottom) || 0);
    const step = pageStep(clientHeight - padding);
    if (Math.abs(wheelPixels(event, lineStep, clientHeight)) <= step) return;
    event.preventDefault();
    const behavior = currentEditorOptions().smoothScrolling ? "smooth" : "instant";
    element.scrollBy({ top: Math.sign(event.deltaY) * step, behavior });
  };
  element.addEventListener("wheel", wheel, { passive: false });
  onCleanup(() => element.removeEventListener("wheel", wheel));
}
