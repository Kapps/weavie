import { createMemo, For, type JSX, Show, useContext } from "solid-js";
import type { AgentFindingPoint, ClientSession } from "../bridge";
import { AgentInlineMarkdown } from "./AgentMarkdown";
import { AgentLinkedText } from "./AgentPaneLinks";
import { agentDisplay } from "./agent-display";
import { AgentRowContext } from "./agent-row-context";
import { findingOpenPoints } from "./block-store";

/**
 * A finding's points as rows: a head over a clipped preview of its text, opening in place to the whole text, its
 * place and its own points.
 */
export function AgentFindingPoints(props: {
  surface?: "activity" | "peek" | undefined;
  points: readonly AgentFindingPoint[];
  /** One pin of one finding row, so a correction starts with its rows closed. */
  pinKey: string;
  session: ClientSession;
}): JSX.Element {
  const state = createMemo(() =>
    findingOpenPoints(
      props.session,
      props.pinKey,
      props.surface === "activity" ? props.points.map((_, index) => index) : [],
    ),
  );
  const open = () => state()[0]();
  const row = useContext(AgentRowContext);
  // Closing another point above it moves the clicked head inside the card, so the head is what stays still.
  const toggle = (index: number, head: HTMLElement) => {
    const [read, write] = state();
    const points = read();
    const change = () =>
      write(
        points.includes(index)
          ? points.filter((point) => point !== index)
          : !props.surface && agentDisplay().findingCollapseOtherPoints
            ? [index]
            : [...points, index],
      );
    if (row === undefined) change();
    else row.readAt(head, change);
  };
  return (
    <ul
      class="agent-finding-points"
      style={{ "--finding-preview-lines": agentDisplay().findingPreviewLines }}
    >
      <For each={props.points}>
        {(point, index) => (
          <Point
            point={point}
            open={open().includes(index())}
            onToggle={(head) => toggle(index(), head)}
            session={props.session}
          />
        )}
      </For>
    </ul>
  );
}

function Point(props: {
  point: AgentFindingPoint;
  open: boolean;
  onToggle: (head: HTMLElement) => void;
  session: ClientSession;
}): JSX.Element {
  return (
    <li class="agent-finding-point" data-open={props.open ? "" : undefined}>
      <div class="ui-row ui-row-stack agent-finding-point-row">
        <div class="ui-row-text">
          <button
            type="button"
            class="agent-finding-point-toggle"
            aria-expanded={props.open}
            data-finding-point=""
            onClick={(event) => props.onToggle(event.currentTarget)}
          >
            <PointHead point={props.point} />
          </button>
          <Show when={!props.open && agentDisplay().findingPreviewLines > 0}>
            <AgentInlineMarkdown
              clampClass="agent-finding-point-preview"
              content={props.point.text}
              session={props.session}
            />
          </Show>
        </div>
      </div>
      <Show when={props.open}>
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
        {(mark) => (
          <span class={`ui-badge agent-finding-mark agent-finding-mark-${mark()}`}>{mark()}</span>
        )}
      </Show>
      <span class="agent-finding-point-name">{props.point.head}</span>
    </span>
  );
}

// A point read whole: its text, its place, and its own points, each with its head.
function PointDetail(props: { point: AgentFindingPoint; session: ClientSession }): JSX.Element {
  return (
    <>
      <p class="agent-finding-point-text">
        <AgentInlineMarkdown content={props.point.text} session={props.session} />
      </p>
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
