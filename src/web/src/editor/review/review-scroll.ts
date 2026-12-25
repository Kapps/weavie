import {
  getWindow,
  scheduleAtNextAnimationFrame,
} from "@codingame/monaco-vscode-api/vscode/vs/base/browser/dom";
import type { IMouseWheelEvent } from "@codingame/monaco-vscode-api/vscode/vs/base/browser/mouseEvent";
import { SmoothScrollableElement } from "@codingame/monaco-vscode-api/vscode/vs/base/browser/ui/scrollbar/scrollableElement";
import {
  Scrollable,
  ScrollbarVisibility,
} from "@codingame/monaco-vscode-api/vscode/vs/base/common/scrollable";
import { registerMiddleClickScroll } from "../../chrome/middle-click-scroll-surface";
import { currentEditorOptions, onEditorOptionsChanged } from "../../editor-options";
import { registerTouchScroll } from "./review-touch-scroll";

// Match Monaco's ViewLayout animation duration.
const SMOOTH_SCROLL_MS = 125;

/** One scroll position drives file placement and Monaco viewports before the browser paints. */
export interface ReviewScroll {
  readonly element: HTMLElement;
  readonly viewport: HTMLElement;
  /** The list that scrolling translates; positions measured against it don't move with the scroll. */
  readonly content: HTMLElement;
  getScrollTop(): number;
  /** The viewport's height from the owner's own scroll dimensions, so callers never measure the DOM. */
  getViewportHeight(): number;
  setScrollTop(top: number): void;
  /** Scrolls to `top`, going the rest of the way as the files reach their real heights if the list is too short. */
  land(top: number): void;
  /** Ends a landing where it is. */
  stay(): void;
  /** Content above the viewport resized the list to `contentHeight`: moves the position and any glide by `delta`. */
  shift(delta: number, contentHeight: number): void;
  setContentHeight(height: number): void;
  onScroll(listener: (userInitiated: boolean) => void): () => void;
  wheel(event: WheelEvent): void;
  dispose(): void;
}

// Monaco's editor width keeps the thumb grabbable beside the Windows 6px edge resize strip.
const SCROLLBAR_SIZE = 14;

/**
 * Scrolls `content` inside `element`, holding what is on screen in place when the bars `above` it come and go.
 * `settled` says whether every mounted file shows all it will.
 */
export function createReviewScroll(
  element: HTMLElement,
  content: HTMLElement,
  above: HTMLElement,
  settled: () => boolean,
): ReviewScroll {
  const state = new Scrollable({
    forceIntegerValues: false,
    smoothScrollDuration: currentEditorOptions().smoothScrolling ? SMOOTH_SCROLL_MS : 0,
    // Monaco can paint the updated editor viewports in this same animation frame.
    scheduleAtNextAnimationFrame: (callback) =>
      scheduleAtNextAnimationFrame(getWindow(element), callback),
  });
  const offOptions = onEditorOptionsChanged((options) => {
    state.setSmoothScrollDuration(options.smoothScrolling ? SMOOTH_SCROLL_MS : 0);
  });
  // The logical extent stays fixed while the painted list moves inside it.
  const extent = document.createElement("div");
  extent.className = "unified-review-scroll-extent";
  extent.appendChild(content);
  const scrollable = new SmoothScrollableElement(
    extent,
    {
      vertical: ScrollbarVisibility.Auto,
      horizontal: ScrollbarVisibility.Hidden,
      verticalScrollbarSize: SCROLLBAR_SIZE,
      useShadows: false,
      alwaysConsumeMouseWheel: true,
      mouseWheelSmoothScroll: true,
    },
    state,
  );
  element.style.setProperty("--review-scrollbar-size", `${SCROLLBAR_SIZE}px`);
  const node = scrollable.getDomNode();
  node.style.overflow = "clip";
  extent.style.overflow = "visible";
  element.appendChild(node);
  content.id = `review-scroll-${crypto.randomUUID()}`;
  const scrollbar = node.querySelector<HTMLElement>(":scope > .scrollbar.vertical")!;
  scrollbar.removeAttribute("aria-hidden");
  scrollbar.setAttribute("role", "scrollbar");
  scrollbar.setAttribute("aria-label", "Review scroll position");
  scrollbar.setAttribute("aria-orientation", "vertical");
  scrollbar.setAttribute("aria-controls", content.id);
  scrollbar.setAttribute("aria-valuemin", "0");
  scrollbar.tabIndex = 0;
  const listeners = new Set<(userInitiated: boolean) => void>();
  let updating = false;
  const update = (change: () => void): void => {
    const previous = updating;
    updating = true;
    try {
      change();
    } finally {
      updating = previous;
    }
  };
  let contentHeight = 0;
  let landing: number | undefined;
  let watch = 0;
  const getScrollTop = (): number => scrollable.getScrollPosition().scrollTop;
  const setScrollTop = (scrollTop: number): void => {
    landing = undefined;
    update(() => scrollable.setScrollPosition({ scrollTop }));
  };
  // A file's size arrives in the frame after it shows, so two settled frames in a row end the landing. The list then
  // grows only by an edit, which must not move the reader.
  const watchLanding = (before: boolean): void => {
    cancelAnimationFrame(watch);
    watch = requestAnimationFrame(() => {
      const now = settled();
      if (now && before) landing = undefined;
      if (landing !== undefined) watchLanding(now);
    });
  };
  const land = (top: number): void => {
    setScrollTop(top);
    if (getScrollTop() >= top) return;
    landing = top;
    watchLanding(false);
  };
  const scrollBy = (delta: number): void =>
    scrollable.setScrollPosition({ scrollTop: getScrollTop() + delta });
  const offMiddleClick = registerMiddleClickScroll(element, () => true, { x: null, y: scrollBy });
  // Nested Monaco scrollables (hovers, peeks) keep their own touch scrolling; root editors defer to the review.
  const ownsTouch = (target: Element): boolean => {
    const inner = target.closest(".monaco-scrollable-element");
    if (inner === null || inner === node) return true;
    const editor = inner.closest(".monaco-editor");
    return (
      editor?.querySelector(".monaco-scrollable-element") === inner &&
      editor.parentElement?.closest(".monaco-scrollable-element") === node
    );
  };
  const offTouch = registerTouchScroll(element, ownsTouch, scrollBy);
  const render = (): void => {
    const top = getScrollTop();
    content.style.transform = `translateY(${-top}px)`;
    scrollbar.setAttribute("aria-valuenow", String(top));
    const dimensions = scrollable.getScrollDimensions();
    scrollbar.setAttribute(
      "aria-valuemax",
      String(Math.max(0, dimensions.scrollHeight - dimensions.height)),
    );
    const userInitiated = !updating;
    if (userInitiated) landing = undefined;
    for (const listener of listeners) listener(userInitiated);
  };
  const layout = (): void => {
    update(() =>
      scrollable.setScrollDimensions({
        width: node.clientWidth,
        height: node.clientHeight,
        scrollHeight: contentHeight,
      }),
    );
  };
  const subscription = scrollable.onScroll(render);
  let heightAbove = above.clientHeight;
  const resized = (): void => {
    const delta = above.checkVisibility() ? above.clientHeight - heightAbove : 0;
    heightAbove += delta;
    // At the very top the bars just push the review down.
    const hold = (): void => {
      if (getScrollTop() > 0) update(() => state.shiftScrollTop(delta, contentHeight));
    };
    // The shorter viewport reaches further, so neither step can clamp the other's position.
    if (delta < 0) hold();
    layout();
    if (delta > 0) hold();
  };
  const observer = new ResizeObserver(resized);
  observer.observe(node);
  observer.observe(above);
  const keydown = (event: KeyboardEvent): void => {
    if (event.target !== scrollbar && event.target !== element) return;
    const dimensions = scrollable.getScrollDimensions();
    const page = dimensions.height;
    let top = getScrollTop();
    switch (event.key) {
      case "ArrowDown":
        top += 40;
        break;
      case "ArrowUp":
        top -= 40;
        break;
      case "PageDown":
        top += page;
        break;
      case "PageUp":
        top -= page;
        break;
      case "Home":
        top = 0;
        break;
      case "End":
        top = dimensions.scrollHeight;
        break;
      default:
        return;
    }
    event.preventDefault();
    event.stopPropagation();
    scrollable.setScrollPosition({ scrollTop: top });
  };
  const focus = (event: FocusEvent): void => {
    const target = event.target;
    if (
      !(target instanceof HTMLElement) ||
      !content.contains(target) ||
      target.closest(".monaco-editor")
    )
      return;
    const viewport = node.getBoundingClientRect();
    const rect = target.getBoundingClientRect();
    const delta =
      rect.top < viewport.top
        ? rect.top - viewport.top
        : Math.max(0, rect.bottom - viewport.bottom);
    if (delta !== 0) setScrollTop(getScrollTop() + delta);
  };
  element.addEventListener("focusin", focus);
  element.addEventListener("keydown", keydown);
  layout();
  render();
  return {
    element,
    viewport: node,
    content,
    getScrollTop,
    getViewportHeight: () => scrollable.getScrollDimensions().height,
    setScrollTop,
    land,
    stay: () => {
      landing = undefined;
    },
    // One step, so the resize can't clamp the position before the shift measures from it.
    shift: (delta, height) => {
      contentHeight = height;
      extent.style.height = `${height}px`;
      update(() => state.shiftScrollTop(delta, height));
      if (landing !== undefined) land(landing + delta);
    },
    setContentHeight: (height) => {
      if (contentHeight === height) return;
      contentHeight = height;
      extent.style.height = `${height}px`;
      layout();
      if (landing !== undefined) land(landing);
    },
    onScroll: (listener) => {
      listeners.add(listener);
      return () => listeners.delete(listener);
    },
    wheel: (event) =>
      scrollable.delegateScrollFromMouseWheelEvent(event as WheelEvent & IMouseWheelEvent),
    dispose: () => {
      cancelAnimationFrame(watch);
      offMiddleClick();
      offTouch();
      offOptions();
      observer.disconnect();
      subscription.dispose();
      element.removeEventListener("keydown", keydown);
      element.removeEventListener("focusin", focus);
      listeners.clear();
      scrollable.dispose();
      state.dispose();
      // Solid removes the DOM after the tab captures its geometry during cleanup.
    },
  };
}
