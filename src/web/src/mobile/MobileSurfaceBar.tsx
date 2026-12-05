import { For, type JSX } from "solid-js";
import { type SwipeSide, trackSidewaysDrag } from "./sideways-drag";

export type MobileSurface = "inbox" | "terminal:claude" | "editor" | "terminal:shell";

const SURFACES: ReadonlyArray<{ id: MobileSurface; label: string }> = [
  { id: "inbox", label: "Sessions" },
  { id: "terminal:claude", label: "Agent" },
  { id: "editor", label: "Code" },
  { id: "terminal:shell", label: "Shell" },
];

/** Compact navigation. Swipes are scoped to the bar so editor and terminal gestures remain untouched. */
export function MobileSurfaceBar(props: {
  active: MobileSurface;
  onSelect: (surface: MobileSurface) => void;
  onSwipeCancel: () => void;
  onSwipeCommit: () => void;
  onSwipeProgress: (target: MobileSurface, direction: SwipeSide, progress: number) => void;
  titleOf: (surface: MobileSurface, label: string) => string;
}): JSX.Element {
  let bar!: HTMLElement;
  let side: SwipeSide = 1;
  let swiped = false;
  let held: number | null = null;

  const adjacent = (delta: SwipeSide): MobileSurface => {
    const current = SURFACES.findIndex((surface) => surface.id === props.active);
    return SURFACES[(current + delta + SURFACES.length) % SURFACES.length]!.id;
  };

  const drag = trackSidewaysDrag({
    start(toward) {
      // One gesture has one destination: its history entry moves as soon as the direction is known.
      side = toward;
      return true;
    },
    move: (travel) =>
      props.onSwipeProgress(adjacent(side), side, Math.min(1, travel / bar.clientWidth)),
    end(commit) {
      if (!commit) return props.onSwipeCancel();
      swiped = true;
      bar.focus({ preventScroll: true });
      props.onSwipeCommit();
    },
  });
  const at = (event: PointerEvent) => ({ x: event.clientX, y: event.clientY });

  return (
    <nav
      class="mobile-surface-bar"
      aria-label="Workspace surfaces"
      tabIndex={-1}
      ref={bar}
      onPointerDown={(event) => {
        swiped = false;
        // A second finger ends the drag; neither finger then swipes.
        drag.down(held === null ? at(event) : null);
        held = event.pointerId;
        if (event.pointerId !== 0 && event.target instanceof Element) {
          event.target.setPointerCapture(event.pointerId);
        }
      }}
      onPointerMove={(event) => event.pointerId === held && drag.move(at(event), true, true)}
      onPointerUp={(event) => {
        if (event.pointerId !== held) return;
        held = null;
        // A release with no move reported before it still swipes the bar.
        drag.move(at(event), true, true);
        drag.up(at(event));
      }}
      onPointerCancel={(event) => {
        if (event.pointerId !== held) return;
        held = null;
        drag.cancel();
      }}
    >
      <For each={SURFACES}>
        {(surface) => (
          <button
            type="button"
            class="mobile-surface-button"
            classList={{ active: props.active === surface.id }}
            aria-current={props.active === surface.id ? "page" : undefined}
            title={props.titleOf(surface.id, surface.label)}
            onClick={(event) => {
              const suppressPointerClick = swiped && event.detail !== 0;
              swiped = false;
              if (!suppressPointerClick) {
                event.currentTarget.focus({ preventScroll: true });
                props.onSelect(surface.id);
              }
            }}
          >
            {surface.label}
          </button>
        )}
      </For>
    </nav>
  );
}
