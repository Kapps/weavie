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
    document.addEventListener("pointerdown", outside, true);
    document.addEventListener("focusin", outside);
    document.addEventListener("keydown", onEscape);
    onCleanup(() => {
      document.removeEventListener("pointerdown", outside, true);
      document.removeEventListener("focusin", outside);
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
    onPointerLeave: leave,
    onFocus: (event: FocusEvent & { currentTarget: HTMLElement }) => {
      if (event.currentTarget.matches(":focus-visible")) open(event);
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
              const place = () => {
                if (!el.isConnected || !element().isConnected) {
                  close();
                  return;
                }
                const rect = element().getBoundingClientRect();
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
              const observer = new ResizeObserver(place);
              observer.observe(el);
              window.addEventListener("resize", place);
              const visibility = new IntersectionObserver((entries) => {
                if (entries.some((entry) => !entry.isIntersecting)) close();
              });
              visibility.observe(element());
              window.addEventListener("scrollend", place, true);
              onCleanup(() => {
                observer.disconnect();
                visibility.disconnect();
                window.removeEventListener("scrollend", place, true);
                window.removeEventListener("resize", place);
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
  return { bind, open, close, render, visible: () => !!anchor() };
}
