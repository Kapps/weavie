import { For, type JSX, Show } from "solid-js";
import type { AgentWorkflowRunRow, AgentWorkflowVisitRow } from "../bridge";
import type { AgentTranscriptEntry } from "./AgentPaneTranscriptTypes";
import { liveNow } from "./live-clock";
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
      <div class="ui-row ui-row-compact agent-rail-head">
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
function outcome(visit: AgentWorkflowVisitRow): string {
  switch (visit.state) {
    case "done":
      return visit.summary.split("\n")[0] ?? "";
    case "skipped":
      return "skipped";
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
export function AgentStageEntry(props: { entry: AgentTranscriptEntry }): JSX.Element {
  const visit = () => props.entry.workflowVisit!;
  const live = () => visit().endedAtMs === null && visit().state !== "skipped";
  const now = liveNow(live);
  const marks = () =>
    [
      visit().pass > 1 ? `${ordinal(visit().pass)} pass` : null,
      visit().role,
      props.entry.fromYou ? `${props.entry.fromYou} from you` : null,
      props.entry.findingCount ? plural(props.entry.findingCount, "finding") : null,
    ].filter((mark): mark is string => mark !== null);
  return (
    <article
      class="agent-entry agent-rail-row agent-rail-stage"
      data-rail-state={props.entry.railState}
      data-visit-state={visit().state}
      style={{ "--rail-depth": props.entry.railDepth ?? 0 }}
    >
      <div class="ui-row ui-row-compact agent-rail-head">
        <span class="agent-rail-node" aria-hidden="true" />
        <span class="ui-row-name agent-rail-name">
          {visit().kind === "task" ? `${visit().task} · ${visit().item}` : visit().stage}
        </span>
        <For each={marks()}>{(mark) => <span class="agent-rail-mark">{mark}</span>}</For>
        <span class="ui-row-note agent-rail-outcome">{outcome(visit())}</span>
        <Show when={visit().state !== "skipped"}>
          <span class="ui-row-note agent-rail-time">
            {formatElapsed((visit().endedAtMs ?? now()) - visit().startedAtMs)}
          </span>
        </Show>
      </div>
    </article>
  );
}
