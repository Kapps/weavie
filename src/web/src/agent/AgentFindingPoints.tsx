import { For, type JSX, Show, useContext } from "solid-js";
import type { AgentFindingPoint, ClientSession } from "../bridge";
import { AgentLinkedText } from "./AgentPaneLinks";
import { agentDisplay } from "./agent-display";
import { AgentRowContext } from "./agent-row-context";
import { findingPointOpen } from "./block-store";

/**
 * A finding's points as rows: a head over a clipped preview of its text, opening in place to the whole text, its
 * place and its own points. Agent text is only ever text.
 */
export function AgentFindingPoints(props: {
  points: readonly AgentFindingPoint[];
  /** One pin of one finding row, so a correction starts with its rows closed. */
  pinKey: string;
  session: ClientSession;
}): JSX.Element {
  return (
    <ul
      class="agent-finding-points"
      style={{ "--finding-preview-lines": agentDisplay().findingPreviewLines }}
    >
      <For each={props.points}>
        {(point, index) => (
          <Point point={point} pointKey={`${props.pinKey}/${index()}`} session={props.session} />
        )}
      </For>
    </ul>
  );
}

function Point(props: {
  point: AgentFindingPoint;
  pointKey: string;
  session: ClientSession;
}): JSX.Element {
  const [open, setOpen] = findingPointOpen(props.session, props.pointKey);
  const row = useContext(AgentRowContext);
  return (
    <li class="agent-finding-point" data-open={open() ? "" : undefined}>
      <button
        type="button"
        class="ui-row ui-row-stack agent-finding-point-row"
        aria-expanded={open()}
        data-finding-point=""
        onClick={() => {
          // Opening a row grows the card under it; the reader keeps the card where it is.
          row?.read();
          setOpen(!open());
        }}
      >
        <span class="ui-row-text">
          <PointHead point={props.point} />
          <Show when={!open() && agentDisplay().findingPreviewLines > 0}>
            <span class="agent-finding-point-preview">{props.point.text}</span>
          </Show>
        </span>
      </button>
      <Show when={open()}>
        <div class="agent-finding-point-body">
          <PointDetail point={props.point} session={props.session} />
        </div>
      </Show>
    </li>
  );
}

function PointHead(props: { point: AgentFindingPoint }): JSX.Element {
  return (
    <span class="agent-finding-point-head">
      <Show when={props.point.mark}>
        {(mark) => <span class={`agent-finding-mark agent-finding-mark-${mark()}`}>{mark()}</span>}
      </Show>
      <span class="agent-finding-point-name">{props.point.head}</span>
    </span>
  );
}

// A point read whole: its text, its place, and its own points, each with its head.
function PointDetail(props: { point: AgentFindingPoint; session: ClientSession }): JSX.Element {
  return (
    <>
      <p class="agent-finding-point-text">{props.point.text}</p>
      <Show when={props.point.where}>
        {(where) => (
          <div class="agent-finding-point-where">
            <AgentLinkedText session={props.session} text={where()} />
          </div>
        )}
      </Show>
      <Show when={props.point.points?.length ? props.point.points : undefined}>
        {(points) => (
          <ul class="agent-finding-subpoints">
            <For each={points()}>
              {(point) => (
                <li class="agent-finding-subpoint">
                  <PointHead point={point} />
                  <PointDetail point={point} session={props.session} />
                </li>
              )}
            </For>
          </ul>
        )}
      </Show>
    </>
  );
}
