import { type JSX, onCleanup, onMount, Show } from "solid-js";
import { Portal } from "solid-js/web";
import { placeRailPopover } from "../chrome/popover-position";
import { liveKeyHint } from "../commands/keys-live";
import { runCommandInSessionWithFeedback } from "../commands/registry";
import { CommandIds } from "../commands/types";
import type { AgentPaneModel } from "./AgentPaneModel";
import { FindingEvidence } from "./FindingEvidence";
import "./finding-readers.css";

export function FindingEntry(props: { model: AgentPaneModel }): JSX.Element {
  const readers = props.model.readers;
  let entry!: HTMLButtonElement;
  onCleanup(() => readers.closePeek());
  return (
    <>
      <Show when={readers.latest().size}>
        <div class="finding-entry">
          <button
            ref={entry}
            type="button"
            class="ui-button"
            title={`Open Finding Activity${liveKeyHint(CommandIds.openFindingActivity)}`}
            onClick={() =>
              void runCommandInSessionWithFeedback(
                props.model.session,
                CommandIds.openFindingActivity,
              )
            }
          >
            Findings <span class="finding-count">{readers.latest().size}</span>
            <Show when={readers.unread().size}>
              <span class="finding-badge">{readers.unread().size} unread</span>
            </Show>
          </button>
        </div>
      </Show>
      <Show when={readers.peek()?.anchor} keyed>
        {(anchor) => (
          <Portal>
            <Peek model={props.model} anchor={anchor} entry={entry} />
          </Portal>
        )}
      </Show>
    </>
  );
}

function Peek(props: {
  model: AgentPaneModel;
  anchor: HTMLElement;
  entry: HTMLButtonElement;
}): JSX.Element {
  const readers = props.model.readers;
  const event = () => readers.byKey().get(readers.peek()?.key ?? "");
  const latest = () => readers.latest().get(event()?.blockKey ?? "");
  let panel!: HTMLDivElement;
  let atCitation = true;
  const visibleAnchor = () => (props.anchor.isConnected && atCitation ? props.anchor : props.entry);
  const close = () => {
    const target = visibleAnchor();
    readers.closePeek();
    target.focus({ preventScroll: true });
  };
  const position = () => {
    const { left, top } = placeRailPopover(
      visibleAnchor().getBoundingClientRect(),
      panel.getBoundingClientRect(),
      { width: window.innerWidth, height: window.innerHeight },
    );
    panel.style.left = `${left}px`;
    panel.style.top = `${top}px`;
  };
  onMount(() => {
    props.anchor.setAttribute("aria-expanded", "true");
    const outside = (e: PointerEvent) => {
      if (e.target instanceof Node && !panel.contains(e.target) && !props.anchor.contains(e.target))
        readers.closePeek();
    };
    const dismiss = (e: KeyboardEvent) => {
      if (e.key !== "Escape") return;
      e.stopPropagation();
      e.preventDefault();
      close();
    };
    const observer = new ResizeObserver(position);
    observer.observe(panel);
    observer.observe(props.anchor);
    const visibility = new IntersectionObserver(([entry]) => {
      atCitation = entry?.isIntersecting ?? false;
      position();
    });
    visibility.observe(props.anchor);
    window.addEventListener("resize", position);
    window.addEventListener("scroll", position, true);
    document.addEventListener("keydown", dismiss, true);
    document.addEventListener("pointerdown", outside, true);
    position();
    panel.focus({ preventScroll: true });
    onCleanup(() => {
      props.anchor.setAttribute("aria-expanded", "false");
      observer.disconnect();
      visibility.disconnect();
      window.removeEventListener("resize", position);
      window.removeEventListener("scroll", position, true);
      document.removeEventListener("keydown", dismiss, true);
      document.removeEventListener("pointerdown", outside, true);
    });
  });
  return (
    <div
      class="ui-card finding-peek"
      data-agent-keeps-focus=""
      role="dialog"
      aria-label="Quick peek"
      tabindex="-1"
      ref={panel}
    >
      <div class="finding-reader-bar">
        <strong>Quick peek</strong>
        <button
          type="button"
          class="ui-button"
          style={{ visibility: latest()?.key !== event()?.key ? "visible" : "hidden" }}
          onClick={() => {
            const corrected = latest();
            if (corrected) readers.showPeek(corrected.key, props.anchor);
            panel.focus({ preventScroll: true });
          }}
        >
          Read correction
        </button>
        <button
          type="button"
          class="ui-button"
          title={`Open in Activity${liveKeyHint(CommandIds.openFindingActivity)}`}
          onClick={() =>
            void runCommandInSessionWithFeedback(
              props.model.session,
              CommandIds.openFindingActivity,
              { id: event()?.id },
            )
          }
        >
          Open in Activity
        </button>
        <button
          class="ui-button"
          type="button"
          aria-label="Close Quick peek"
          title="Close Quick peek (Esc)"
          onClick={close}
        >
          ×
        </button>
      </div>
      <Show when={event()} keyed>
        {(item) => (
          <div class="finding-reader-body">
            <div class="ui-section-label">{item.id}</div>
            <strong>{readers.title(item)}</strong>
            <FindingEvidence
              readers={readers}
              event={item}
              surface="peek"
              session={props.model.session}
            />
          </div>
        )}
      </Show>
    </div>
  );
}
