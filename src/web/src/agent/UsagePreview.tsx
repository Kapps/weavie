import {
  createEffect,
  createMemo,
  createSignal,
  createUniqueId,
  type JSX,
  onCleanup,
  Show,
} from "solid-js";
import { Portal } from "solid-js/web";

/** The anchor keeps its own action. Hover, focus and touch share a transient, viewport-bound preview. */
export function createUsagePreview(key: () => unknown) {
  const id = `agent-usage-${createUniqueId()}`;
  const [anchor, setAnchor] = createSignal<HTMLElement | null>(null);
  let popup: HTMLElement | undefined;
  let closing: ReturnType<typeof setTimeout> | undefined;
  const keep = () => clearTimeout(closing);
  const close = () => {
    keep();
    setAnchor(null);
  };
  const leave = () => {
    keep();
    closing = setTimeout(close, 160);
  };
  const open = (event: { currentTarget: HTMLElement }) => {
    keep();
    setAnchor(event.currentTarget);
  };
  const identity = createMemo(key);
  createEffect(() => {
    identity();
    close();
  });
  onCleanup(close);
  createEffect(() => {
    const element = anchor();
    if (!element) return;
    const outside = (event: Event) => {
      if (
        event.target instanceof Node &&
        !element.contains(event.target) &&
        !popup?.contains(event.target)
      )
        close();
    };
    const onEscape = (event: KeyboardEvent) => {
      if (event.key === "Escape") close();
    };
    // A preview under the pointer stays until the pointer leaves, whatever focus does meanwhile.
    const focusOutside = (event: FocusEvent) => {
      if (!element.matches(":hover") && !popup?.matches(":hover")) outside(event);
    };
    document.addEventListener("pointerdown", outside, true);
    document.addEventListener("focusin", focusOutside);
    document.addEventListener("keydown", onEscape);
    onCleanup(() => {
      document.removeEventListener("pointerdown", outside, true);
      document.removeEventListener("focusin", focusOutside);
      document.removeEventListener("keydown", onEscape);
    });
  });
  const bind = {
    get "aria-describedby"() {
      return anchor() ? id : undefined;
    },
    onPointerMove: (event: PointerEvent & { currentTarget: HTMLElement }) => {
      if (event.pointerType !== "touch") open(event);
    },
    onClick: (event: MouseEvent & { currentTarget: HTMLElement }) => {
      // A pane click normally returns focus to the composer.
      event.stopPropagation();
      open(event);
    },
    onPointerEnter: keep,
    onPointerLeave: leave,
    onFocus: (event: FocusEvent & { currentTarget: HTMLElement }) => {
      if (event.currentTarget.matches(":focus-visible")) open(event);
    },
    onKeyDown: (event: KeyboardEvent) => {
      if (!popup || popup.scrollHeight <= popup.clientHeight) return;
      const distance = {
        ArrowDown: 40,
        ArrowUp: -40,
        PageDown: popup.clientHeight,
        PageUp: -popup.clientHeight,
      };
      if (!Object.hasOwn(distance, event.key)) return;
      event.preventDefault();
      popup.scrollBy(0, distance[event.key as keyof typeof distance]);
    },
    onBlur: leave,
  };
  const render = (content: () => JSX.Element) => (
    <Show when={anchor()}>
      {(element) => (
        <Portal>
          <div
            role="tooltip"
            id={id}
            class="agent-usage-tooltip"
            onPointerEnter={keep}
            onPointerLeave={leave}
            ref={(el) => {
              popup = el;
              const target = element();
              let lastRect: DOMRect | undefined;
              const place = (rect: DOMRect) => {
                lastRect = rect;
                if (!el.isConnected || !target.isConnected) {
                  close();
                  return;
                }
                const margin = 8;
                const right = innerWidth - rect.right - margin;
                const left = rect.left - margin;
                const side = right >= el.offsetWidth || left >= el.offsetWidth;
                const above = rect.top - margin;
                const below = innerHeight - rect.bottom - margin;
                el.style.maxHeight = `${Math.max(0, side ? innerHeight - margin * 2 : Math.max(above, below))}px`;
                el.style.left = `${
                  side
                    ? right >= el.offsetWidth
                      ? rect.right
                      : rect.left - el.offsetWidth
                    : Math.max(margin, Math.min(rect.left, innerWidth - el.offsetWidth - margin))
                }px`;
                el.style.top = `${
                  side
                    ? Math.max(margin, Math.min(rect.top, innerHeight - el.offsetHeight - margin))
                    : above >= below
                      ? rect.top - el.offsetHeight
                      : rect.bottom
                }px`;
              };
              const resize = () => place(target.getBoundingClientRect());
              const observer = new ResizeObserver(resize);
              observer.observe(el);
              window.addEventListener("resize", resize);
              const visibility = new IntersectionObserver((entries) => {
                if (entries.some((entry) => !entry.isIntersecting)) close();
              });
              visibility.observe(target);
              // A streaming transcript can move the anchor without a scroll or resize event.
              let frame: number;
              const follow = () => {
                frame = requestAnimationFrame(follow);
                const rect = target.getBoundingClientRect();
                if (
                  !lastRect ||
                  rect.x !== lastRect.x ||
                  rect.y !== lastRect.y ||
                  rect.width !== lastRect.width ||
                  rect.height !== lastRect.height
                )
                  place(rect);
              };
              frame = requestAnimationFrame(follow);
              onCleanup(() => {
                observer.disconnect();
                visibility.disconnect();
                cancelAnimationFrame(frame);
                window.removeEventListener("resize", resize);
                popup = undefined;
              });
            }}
          >
            {content()}
          </div>
        </Portal>
      )}
    </Show>
  );
  return { bind, close, render, visible: () => !!anchor() };
}
