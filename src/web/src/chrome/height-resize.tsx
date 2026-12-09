import type { Accessor, JSX } from "solid-js";
import { createResizeDrag } from "./resize-drag";
import "./height-resize.css";

/** A bottom edge that starts at the body's rendered height, including when content sized it. */
export function createHeightResize(options: {
  measure: () => number;
  saved: Accessor<number | null>;
  save: (height: number) => void;
  minimum: number;
}) {
  const drag = createResizeDrag({
    saved: options.measure,
    save: options.save,
    measure: (start) => {
      const from = options.measure();
      return (move) => Math.max(options.minimum, from + move.clientY - start.clientY);
    },
  });
  return {
    height: () => (drag.dragging() ? drag.size() : options.saved()),
    Handle: (props: {
      label: string;
      hint: string;
      bind?: (element: HTMLButtonElement) => void;
    }): JSX.Element => (
      <button
        ref={props.bind}
        type="button"
        class="height-resize-handle"
        aria-label={props.label}
        title={`${props.label}${props.hint} · Drag, or press ArrowUp or ArrowDown, to resize`}
        onPointerDown={drag.start}
        on:keydown={(event) => {
          if (event.key !== "ArrowUp" && event.key !== "ArrowDown") return;
          event.preventDefault();
          event.stopPropagation();
          options.save(
            Math.max(options.minimum, options.measure() + (event.key === "ArrowDown" ? 40 : -40)),
          );
        }}
      />
    ),
  };
}
