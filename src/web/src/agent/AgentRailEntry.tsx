import { batch, type JSX, Show, useContext } from "solid-js";
import type { AgentWorkflowRunRow, AgentWorkflowVisitRow, ClientSession } from "../bridge";
import { DisclosureIcon } from "./AgentDisclosure";
import type { AgentTranscriptEntry } from "./AgentPaneTranscriptTypes";
import { visitKey } from "./AgentWorkflowExtents";
import { AgentRowContext } from "./agent-row-context";
import { liveNow } from "./live-clock";
import { agentPaneModel } from "./pane-store";
import { formatElapsed } from "./turn-progress";

const runStates: Record<AgentWorkflowRunRow["state"], string> = {
  running: "running",
  needsYou: "needs you",
  paused: "paused",
  done: "finished",
  cancelled: "stopped",
};

/** A workflow run's title on its rail: its workflow, how it stands, and how long it has run. */
export function AgentRunEntry(props: { entry: AgentTranscriptEntry }): JSX.Element {
  const run = () => props.entry.workflowRun!;
  const now = liveNow(() => run().endedAtMs === null);
  return (
    <article class="agent-entry agent-rail-row agent-rail-title" data-run-state={run().state}>
      <div class="ui-row ui-row-compact ui-row-stack agent-rail-head">
        <span class="agent-rail-node" aria-hidden="true" />
        <span class="ui-row-name agent-rail-name">{run().workflow}</span>
        <span class="ui-row-note agent-rail-outcome">{runStates[run().state]}</span>
        <span class="ui-row-note agent-rail-time">
          {formatElapsed((run().endedAtMs ?? now()) - run().startedAtMs)}
        </span>
      </div>
    </article>
  );
}

const ordinal = (count: number): string =>
  `${count}${count % 10 === 2 && count % 100 !== 12 ? "nd" : count % 10 === 3 && count % 100 !== 13 ? "rd" : count % 10 === 1 && count % 100 !== 11 ? "st" : "th"}`;

const plural = (count: number, one: string): string => `${count} ${one}${count === 1 ? "" : "s"}`;

/** What a stage's row says it came to: its summary's first line, or where it stands while it has none. */
function outcome(visit: AgentWorkflowVisitRow, expanded: boolean): string {
  switch (visit.state) {
    case "done":
      return expanded ? visit.summary : (visit.summary.split("\n", 1)[0] ?? "");
    case "skipped":
      return visit.reason.length > 0 ? `skipped · ${visit.reason}` : "skipped";
    case "paused":
      return visit.reason;
    case "asking":
      return "needs you";
    case "left":
      return "left";
    case "cancelled":
      return "stopped";
    default:
      return "working";
  }
}

/** One stage visit on its run's rail: its name and marks, what it came to, and how long it took. */
export function AgentStageEntry(props: {
  entry: AgentTranscriptEntry;
  session: ClientSession;
}): JSX.Element {
  const visit = () => props.entry.workflowVisit!;
  const row = useContext(AgentRowContext);
  // A folded stage opens on its panel and folds again, its row held where the reader clicked it.
  const foldable = () => props.entry.railState === "folded" || props.entry.railState === "opened";
  const toggle = () =>
    batch(() => {
      row?.read();
      agentPaneModel(props.session)?.setStageOpen(
        visitKey(visit().run, visit().id),
        props.entry.railState === "folded",
      );
    });
  const live = () => visit().endedAtMs === null && visit().state !== "skipped";
  const now = liveNow(live);
  const name = () =>
    visit().kind === "task" ? `${visit().task} · ${visit().item}` : visit().stage;
  const description = () => outcome(visit(), props.entry.railState === "opened");
  const marks = () =>
    [
      visit().pass > 1 ? `${ordinal(visit().pass)} pass` : null,
      visit().role,
      props.entry.fromYou ? `${props.entry.fromYou} from you` : null,
      props.entry.findingCount ? plural(props.entry.findingCount, "finding") : null,
    ]
      .filter((mark) => mark !== null)
      .join(" · ");
  const head = () => (
    <>
      <span class="agent-rail-node" aria-hidden="true" />
      <Show when={foldable()}>
        <DisclosureIcon />
      </Show>
      <span class="ui-row-name agent-rail-name" title={name()}>
        {name()}
      </span>
      <span
        class="agent-rail-outcome"
        classList={{ "ui-prose": visit().state === "done" || visit().reason.length > 0 }}
        title={description()}
      >
        {description()}
      </span>
      <Show when={marks()}>
        {(text) => (
          <span class="ui-row-note agent-rail-mark" title={text()}>
            {text()}
          </span>
        )}
      </Show>
      <Show when={visit().state !== "skipped"}>
        <span class="ui-row-note agent-rail-time">
          {formatElapsed((visit().endedAtMs ?? now()) - visit().startedAtMs)}
        </span>
      </Show>
    </>
  );
  return (
    <article
      class="agent-entry agent-rail-row agent-rail-stage"
      data-rail-state={props.entry.railState}
      data-visit-state={visit().state}
      style={{ "--rail-depth": props.entry.railDepth ?? 0 }}
    >
      <Show
        when={foldable()}
        fallback={<div class="ui-row ui-row-compact ui-row-stack agent-rail-head">{head()}</div>}
      >
        <button
          type="button"
          class="ui-row ui-row-compact ui-row-stack agent-rail-head"
          aria-expanded={props.entry.railState === "opened"}
          onClick={toggle}
        >
          {head()}
        </button>
      </Show>
    </article>
  );
}
