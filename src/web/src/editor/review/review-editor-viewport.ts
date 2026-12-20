import { EventType as GestureEvent } from "@codingame/monaco-vscode-api/vscode/vs/base/browser/touch";
import { registerMiddleClickScroll } from "../../chrome/middle-click-scroll-surface";
import { monaco } from "../monaco-setup";
import type { ReviewScroll } from "./review-scroll";

// Band growth quantum: a crossing relayouts once per step instead of once per frame.
const BAND_STEP = 256;

// Layout positions are whole 1/64 px units; a rect read through a fractional scroll transform carries float32
// noise around them, which would otherwise leak into restored scroll positions.
const layoutPx = (value: number): number => Math.round(value * 64) / 64;

/** Keeps Monaco's rendered window inside a full-height section owned by the review scroller. */
export function createReviewEditorViewport(
  container: HTMLElement,
  mount: HTMLElement,
  scrollOwner: ReviewScroll,
  header: HTMLElement,
  createEditor: (dimension: monaco.editor.IDimension) => monaco.editor.IStandaloneCodeEditor,
): {
  editor: monaco.editor.IStandaloneCodeEditor;
  bounds(): { top: number; bottom: number; height: number };
  layout(): void;
  shift(delta: number): void;
  reveal(top: number): void;
  update(change: () => void): void;
  dispose(): void;
} {
  const scroller = scrollOwner.viewport;
  let disposed = false;
  let syncing = false;
  let updateDepth = 0;
  let containerTop = 0;
  let containerHeight = 0;
  let width = 0;
  let headerHeight = 0;
  let viewportHeight = 0;
  const measure = (): void => {
    containerTop = layoutPx(
      container.getBoundingClientRect().top - scrollOwner.content.getBoundingClientRect().top,
    );
    containerHeight = container.clientHeight;
    width = container.clientWidth;
    headerHeight = layoutPx(header.getBoundingClientRect().height);
    viewportHeight = scroller.clientHeight;
  };
  // The absolute editor mount cannot change the reserved section geometry.
  measure();
  let dimension = { width, height: 0 };
  const editor = createEditor(dimension);

  // Coordinates are local to the editor content; scrolling never needs a DOM measurement.
  const viewportTop = (): number => scrollOwner.getScrollTop() + headerHeight - containerTop;
  const bounds = (): { top: number; bottom: number; height: number } => {
    const top = viewportTop();
    const height = Math.max(0, viewportHeight - headerHeight);
    return {
      top,
      bottom: Math.min(top + height, containerHeight, editor.getContentHeight()),
      height,
    };
  };

  const sync = (): void => {
    if (disposed || updateDepth !== 0) return;
    const wasSyncing = syncing;
    syncing = true;
    try {
      const viewport = bounds();
      const contentHeight = Math.min(editor.getContentHeight(), containerHeight);
      const top = Math.min(contentHeight, Math.max(0, Math.ceil(viewport.top)));
      // Round the visible extent independently: fractional scrolling must not resize an interior band.
      const visible = Math.max(
        0,
        Math.floor(Math.min(viewport.height + Math.min(viewport.top, 0), contentHeight - top)),
      );
      // A section growing into view from below is the half of a file boundary that can be de-thrashed without
      // touching Monaco's scroll range: its band starts at content row 0 throughout, so rounding the height up to a
      // coarse step, never past the viewport, costs a few clipped rows and saves a layout on most frames of the crossing. A focused editor
      // keeps the exact extent, because Monaco moves its own cursor against this height: a band taller than what is
      // on screen would let ArrowDown or Find travel to rows the reader cannot see, and without Monaco scrolling
      // there is no `onDidScrollChange` for the review to follow.
      const height =
        viewport.top < 0 && visible > 0 && !mount.contains(mount.ownerDocument.activeElement)
          ? Math.min(
              contentHeight - top,
              Math.floor(viewport.height),
              Math.ceil(visible / BAND_STEP) * BAND_STEP,
            )
          : visible;
      const resized = dimension.width !== width || dimension.height !== height;
      // Let Monaco coordinate rendering after both the size and scroll position are updated.
      if (resized) {
        // Monaco clamps an offscreen zero-height request; compare requests, not its clamped result.
        dimension = { width, height };
        editor.layout(dimension, true);
      }
      const moved = editor.getScrollTop() !== top;
      const transform = `translateY(${top}px)`;
      if (mount.style.transform !== transform) mount.style.transform = transform;
      if (moved) editor.setScrollTop(top, monaco.editor.ScrollType.Immediate);
    } finally {
      syncing = wasSyncing;
    }
  };
  const layout = (): void => {
    if (disposed || updateDepth !== 0) return;
    measure();
    sync();
  };
  // Moving the section moves every descendant with it, so the container's offset shifts by exactly the same
  // amount. Re-measuring instead would read geometry right after the write that moved it, forcing a synchronous
  // layout mid-scroll.
  const shift = (delta: number): void => {
    if (disposed || delta === 0) return;
    containerTop += delta;
    // A deferred shift needs no sync: update() ends in layout(), which re-measures.
    if (updateDepth === 0) sync();
  };
  const observer = new ResizeObserver(layout);
  observer.observe(scroller);
  observer.observe(container);
  observer.observe(header);
  const unsubscribe = scrollOwner.onScroll(sync);
  mount.addEventListener("focusin", sync);
  const reveal = (top: number): void => {
    if (disposed) return;
    scrollOwner.setScrollTop(containerTop - headerHeight + top);
    sync();
  };
  // Native editor navigation feeds the same scroll owner as wheel and scrollbar input.
  const scroll = editor.onDidScrollChange((event) => {
    if (!syncing && event.scrollTopChanged && !event.scrollHeightChanged) {
      // An incoming band starts at editor row zero while the previous file still fills part of the review.
      const leadingGap = dimension.height > 0 ? Math.max(0, -viewportTop()) : 0;
      reveal(event.scrollTop - leadingGap);
    }
  });
  const ownsTarget = (target: Element): boolean => {
    const root = editor.getDomNode();
    const scrollable = target.closest(".monaco-scrollable-element");
    return (
      root !== null &&
      target.closest(".monaco-editor") === root &&
      (scrollable === null ||
        !root.contains(scrollable) ||
        scrollable === root.querySelector(".monaco-scrollable-element"))
    );
  };
  const offMiddleClick = registerMiddleClickScroll(editor.getDomNode()!, ownsTarget, {
    x: (delta) => editor.setScrollLeft(editor.getScrollLeft() + delta),
    y: null,
  });
  const wheel = (event: WheelEvent): void => {
    const target = event.target;
    if (!(target instanceof Element) || !ownsTarget(target)) return;
    // The review owns root-editor scrolling; nested widgets keep Monaco's own wheel handling.
    event.stopPropagation();
    const horizontal = event.deltaX || (event.shiftKey ? event.deltaY : 0);
    if (horizontal === 0) {
      scrollOwner.wheel(event);
      return;
    }
    const unit =
      event.deltaMode === WheelEvent.DOM_DELTA_LINE
        ? editor.getOption(monaco.editor.EditorOption.lineHeight)
        : event.deltaMode === WheelEvent.DOM_DELTA_PAGE
          ? editor.getLayoutInfo().width
          : 1;
    editor.setScrollLeft(editor.getScrollLeft() + horizontal * unit);
    if (event.shiftKey || event.deltaY === 0) {
      event.preventDefault();
    } else {
      scrollOwner.wheel(event);
    }
  };
  mount.addEventListener("wheel", wheel, { capture: true, passive: false });
  // The review's touch scroller drags it vertically; the editor keeps only its own horizontal pan.
  const gesture = (event: Event): void => {
    // Monaco's post-release fling carries no initialTarget, so key on the lines node it is dispatched to.
    if (!(event.target instanceof Element) || !ownsTarget(event.target)) return;
    event.stopPropagation();
    const dx = (event as Event & { translationX: number }).translationX;
    if (dx !== 0) editor.setScrollLeft(editor.getScrollLeft() - dx);
  };
  mount.addEventListener(GestureEvent.Change, gesture, { capture: true });
  sync();
  return {
    editor,
    bounds,
    layout,
    shift,
    reveal,
    update: (change) => {
      const wasSyncing = syncing;
      syncing = true;
      updateDepth += 1;
      try {
        change();
      } finally {
        updateDepth -= 1;
        try {
          if (updateDepth === 0) layout();
        } finally {
          syncing = wasSyncing;
        }
      }
    },
    dispose: () => {
      disposed = true;
      observer.disconnect();
      unsubscribe();
      mount.removeEventListener("focusin", sync);
      offMiddleClick();
      mount.removeEventListener("wheel", wheel, { capture: true });
      mount.removeEventListener(GestureEvent.Change, gesture, { capture: true });
      scroll.dispose();
    },
  };
}
