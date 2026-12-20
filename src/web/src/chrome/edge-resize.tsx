import type { Accessor, JSX } from "solid-js";
import { createResizeDrag } from "./resize-drag";
import "./edge-resize.css";

/** A resize edge that starts at the element's rendered size, including when content sized it. */
export function createEdgeResize(options: {
  axis: "x" | "y";
  measure: () => number;
  saved: Accessor<number | null>;
  save: (size: number) => void;
  // Measured as a drag or key press starts: the size it may reach, and whether the edge grows toward lower coordinates.
  limit: () => (size: number) => number;
  reversed: () => boolean;
}) {
  const [back, forward] =
    options.axis === "y" ? ["ArrowUp", "ArrowDown"] : ["ArrowLeft", "ArrowRight"];
  const at = (event: PointerEvent): number =>
    options.axis === "y" ? event.clientY : event.clientX;
  const resizeBy = (delta: number): number =>
    Math.round(options.limit()(options.measure() + (options.reversed() ? -delta : delta)));
  const drag = createResizeDrag({
    saved: options.measure,
    save: options.save,
    measure: (start) => {
      const from = options.measure();
      const limit = options.limit();
      const sign = options.reversed() ? -1 : 1;
      return (move) => limit(from + sign * (at(move) - at(start)));
    },
  });
  return {
    size: () => (drag.dragging() ? drag.size() : options.saved()),
    Handle: (props: {
      label: string;
      hint: string;
      bind?: (element: HTMLButtonElement) => void;
    }): JSX.Element => (
      <button
        ref={props.bind}
        type="button"
        class="edge-resize-handle"
        data-axis={options.axis}
        aria-label={props.label}
        title={`${props.label}${props.hint} · Drag, or press ${back} or ${forward}, to resize`}
        onPointerDown={drag.start}
        on:keydown={(event) => {
          if (event.key !== back && event.key !== forward) return;
          event.preventDefault();
          event.stopPropagation();
          options.save(resizeBy(event.key === forward ? 40 : -40));
        }}
      />
    ),
  };
}

/** A bottom edge no shorter than `minimum`. */
export const createHeightResize = (options: {
  measure: () => number;
  saved: Accessor<number | null>;
  save: (height: number) => void;
  minimum: number;
}) =>
  createEdgeResize({
    ...options,
    axis: "y",
    limit: () => (height) => Math.max(options.minimum, height),
    reversed: () => false,
  });
