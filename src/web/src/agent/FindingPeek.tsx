import { createEffect, createSignal, type JSX, on, onCleanup, onMount, Show } from "solid-js";
import { Portal } from "solid-js/web";
import { createEdgeResize } from "../chrome/edge-resize";
import { insideOmnibar } from "../chrome/omnibar-controller";
import { peekWidth, setPeekWidth } from "../chrome/rail-state";
import { setContext } from "../commands/context";
import { liveKeyHint } from "../commands/keys-live";
import { registerCommand, runCommandInSessionWithFeedback } from "../commands/registry";
import { CommandIds } from "../commands/types";
import { currentFonts } from "../fonts";
import type { AgentPaneModel } from "./AgentPaneModel";
import { FindingEvidence } from "./FindingEvidence";
import { anchorFindingPeek, type PeekEdge, peekWidthLimit } from "./finding-peek-position";
import type { PeekAnchor } from "./finding-readers";
import "./finding-readers.css";

// Until dragged, Quick peek is this many of the reading font's em wide: about 100 characters a line.
const DEFAULT_EMS = 48;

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
  anchor: PeekAnchor;
  entry: HTMLButtonElement;
}): JSX.Element {
  const readers = props.model.readers;
  const event = () => readers.byKey().get(readers.peek()?.key ?? "");
  const latest = () => readers.latest().get(event()?.blockKey ?? "");
  let panel!: HTMLDivElement;
  let body!: HTMLElement;
  let handle!: HTMLButtonElement;
  let placement: ReturnType<typeof anchorFindingPeek>;
  const [edge, setEdge] = createSignal<PeekEdge>("none");
  const resize = createEdgeResize({
    axis: "x",
    measure: () => panel.getBoundingClientRect().width,
    saved: () => peekWidth() || null,
    save: setPeekWidth,
    limit: () => peekWidthLimit(panel, edge()),
    reversed: () => edge() === "left",
  });
  const width = () => resize.size() ?? DEFAULT_EMS * currentFonts().editor.size;
  const close = () => {
    const target = placement.anchor();
    readers.closePeek();
    target.focus({ preventScroll: true });
  };
  onMount(() => {
    placement = anchorFindingPeek(panel, props.anchor, props.entry, width, setEdge);
    createEffect(on(resize.size, placement.place, { defer: true }));
    props.anchor.citation.setAttribute("aria-expanded", "true");
    createEffect(() => setContext("agentFindingPeekResizable", edge() !== "none"));
    const unregister = registerCommand(CommandIds.resizeFindingPeek, (_args, { session }) => {
      if (session !== props.model.session) return false;
      handle.focus();
    });
    // The omnibar, where its commands are picked, is not outside it.
    const outside = (e: PointerEvent) => {
      if (
        e.target instanceof Node &&
        !panel.contains(e.target) &&
        !props.anchor.citation.contains(e.target) &&
        !insideOmnibar(e.target)
      )
        readers.closePeek();
    };
    const dismiss = (e: KeyboardEvent) => {
      if (e.key !== "Escape" || insideOmnibar(e.target as Node)) return;
      e.stopPropagation();
      e.preventDefault();
      close();
    };
    document.addEventListener("keydown", dismiss, true);
    document.addEventListener("pointerdown", outside, true);
    body.focus({ preventScroll: true });
    onCleanup(() => {
      props.anchor.citation.setAttribute("aria-expanded", "false");
      setContext("agentFindingPeekResizable", false);
      unregister();
      placement.dispose();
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
      data-agent-filter-host=""
      data-edge={edge()}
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
            body.scrollTop = 0;
            body.focus({ preventScroll: true });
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
      <section class="finding-reader-body" tabindex="0" aria-label="Finding evidence" ref={body}>
        <Show when={event()} keyed>
          {(item) => (
            <>
              <div class="ui-section-label">{item.id}</div>
              <strong>{readers.title(item)}</strong>
              <FindingEvidence
                readers={readers}
                event={item}
                surface="peek"
                session={props.model.session}
              />
            </>
          )}
        </Show>
      </section>
      <resize.Handle
        label="Resize Quick Peek"
        hint={liveKeyHint(CommandIds.resizeFindingPeek)}
        bind={(element) => {
          handle = element;
        }}
      />
    </div>
  );
}
