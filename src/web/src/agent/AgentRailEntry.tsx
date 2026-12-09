import { batch, createSignal, For, type JSX, Show, useContext } from "solid-js";
import type { AgentWorkflowRunRow, ClientSession } from "../bridge";
import { useMediaQuery } from "../mobile/useCompactMode";
import { DisclosureIcon, RowDisclosure } from "./AgentDisclosure";
import { AgentMarkdown } from "./AgentMarkdown";
import type { AgentTranscriptEntry } from "./AgentPaneTranscriptTypes";
import { headline } from "./AgentWorkflowRailSteps";
import { AgentRowContext } from "./agent-row-context";
import { liveNow } from "./live-clock";
import { inspectUsage, tokenLabel } from "./model-usage";
import { agentPaneModel } from "./pane-store";
import { formatElapsed } from "./turn-progress";
import { UsageDetail, UsageRow } from "./UsageDetail";
import { createUsagePreview } from "./UsagePreview";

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

/** What a stage's row says it came to: its summary's outcome, or where it stands while it has none. */
function outcome(entry: AgentTranscriptEntry): string {
  const visit = entry.workflowVisit!;
  if (entry.railDecision) return entry.railAnswer ?? "";
  switch (visit.state) {
    case "done":
      return visit.kind === "list" && entry.railEmpty ? "none" : headline(visit.summary);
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

// The stages whose full summary the reader opened; a row scrolled out of the list and back keeps its choice.
const [summariesOpen, setSummariesOpen] = createSignal<ReadonlySet<string>>(new Set());

/**
 * One stage visit on its run's rail. Folded, it is a row: its name and marks, what it came to, and how long it took.
 * Showing its rows, it heads their frame: its name as a label, then its outcome in full. `pinned` is that head alone,
 * held at the pane's top while the stage is read.
 */
export function AgentStageEntry(props: {
  entry: AgentTranscriptEntry;
  session: ClientSession;
  pinned: boolean;
}): JSX.Element {
  const visit = () => props.entry.workflowVisit!;
  const touch = useMediaQuery("(pointer: coarse)");
  const preview = createUsagePreview(() =>
    [props.session.address.incarnation, visit().run, visit().id].join("/"),
  );
  const inspection = inspectUsage(
    () => props.session,
    preview.visible,
    () => ({ run: visit().run, visit: visit().id }),
  );
  const timing = () => inspection.detail()?.timing;
  const durations = () => {
    const times = new Map<string, number>();
    for (const period of timing()?.periods ?? [])
      times.set(
        period.kind,
        (times.get(period.kind) ?? 0) + Math.max(0, (period.end ?? now()) - period.start),
      );
    return [...times.entries()];
  };
  const row = useContext(AgentRowContext);
  const fold = () => props.entry.railFold;
  const heads = () => props.entry.railFrame?.head === props.entry.id;
  // A fold keeps the row the reader clicked where they clicked it. Read first: the pinned head goes with the scroll.
  const toggle = () => {
    preview.close();
    const key = fold()!;
    const open = props.entry.railState === "folded";
    const model = agentPaneModel(props.session);
    batch(() => {
      row?.read();
      model?.setStageOpen(key, open);
    });
  };
  const live = () => visit().endedAtMs === null && visit().state !== "skipped";
  const now = liveNow(() => live() || timing()?.visit.ended === null);
  const name = () =>
    props.entry.railDecision
      ? "decision"
      : visit().kind === "task"
        ? `${visit().task} · ${visit().item}`
        : visit().stage;
  // A group that still runs is a label over its steps, which say where it stands.
  const description = () =>
    props.entry.railLabel && props.entry.railState === "live" ? "" : outcome(props.entry);
  const marks = () =>
    [
      visit().pass > 1 ? `${ordinal(visit().pass)} pass` : null,
      props.entry.railDecision ? null : visit().role,
      props.entry.fromYou ? `${props.entry.fromYou} from you` : null,
      props.entry.findingCount ? plural(props.entry.findingCount, "finding") : null,
    ]
      .filter(Boolean)
      .join(" · ");
  const time = () =>
    props.entry.railDecision || visit().state === "skipped"
      ? null
      : formatElapsed((visit().endedAtMs ?? now()) - visit().startedAtMs);
  const rest = () =>
    props.entry.railDecision || visit().summary === headline(visit().summary)
      ? null
      : visit().summary;
  const summaryOpen = () => summariesOpen().has(props.entry.id);

  const line = () => (
    <>
      <span class="agent-rail-node" aria-hidden="true" />
      <Show when={fold() !== undefined}>
        <DisclosureIcon />
      </Show>
      <span class="ui-row-name agent-rail-name" title={name()}>
        {name()}
      </span>
      <span class="agent-rail-outcome" title={description()}>
        {description()}
      </span>
      <Show when={marks()}>
        {(text) => (
          <span class="ui-row-note agent-rail-mark" title={text()}>
            {text()}
          </span>
        )}
      </Show>
      <Show when={time()}>
        {(text) => <span class="ui-row-note agent-rail-time">{text()}</span>}
      </Show>
    </>
  );
  const box = () => (
    <>
      <span class="agent-rail-box-top">
        <span class="agent-entry-label agent-rail-name" title={name()}>
          {name()}
        </span>
        <Show when={props.entry.railState === "live"}>
          <span class="ui-row-note agent-rail-outcome">{description()}</span>
        </Show>
        <span class="ui-row-note agent-rail-mark">{marks()}</span>
        <Show when={time()}>
          {(text) => <span class="ui-row-note agent-rail-time">{text()}</span>}
        </Show>
      </span>
      <Show when={props.entry.railState !== "live" && description()}>
        {(text) => <span class="agent-rail-outcome agent-rail-box-title">{text()}</span>}
      </Show>
    </>
  );
  const head = (classes: string, content: () => JSX.Element) => (
    <Show
      when={fold() !== undefined}
      fallback={
        <div class={classes} tabindex={0} {...(props.entry.railDecision ? {} : preview.bind)}>
          {content()}
        </div>
      }
    >
      <button
        type="button"
        class={classes}
        {...(props.entry.railDecision ? {} : preview.bind)}
        aria-expanded={props.entry.railState === "opened"}
        onClick={toggle}
      >
        {content()}
      </button>
    </Show>
  );
  return (
    <article
      class="agent-entry agent-rail-row agent-rail-stage"
      classList={{ "agent-rail-label": props.entry.railLabel === true }}
      data-rail-state={props.entry.railState}
      data-visit-state={visit().state}
      data-rail-box={heads() ? props.entry.railFrame!.tone : undefined}
      style={{ "--rail-depth": props.entry.railDepth ?? 0 }}
    >
      <Show
        when={heads()}
        fallback={head("ui-row ui-row-compact ui-row-stack agent-rail-head", line)}
      >
        {head("ui-row ui-row-stack agent-rail-box-head", box)}
        <Show when={!props.pinned && rest()}>
          {(summary) => (
            <RowDisclosure
              label="Summary"
              open={summaryOpen()}
              onToggle={(open) =>
                batch(() => {
                  row?.read();
                  setSummariesOpen((before) => {
                    const after = new Set(before);
                    if (open) after.add(props.entry.id);
                    else after.delete(props.entry.id);
                    return after;
                  });
                })
              }
            >
              <AgentMarkdown
                attachable={false}
                cacheKey={visit()}
                content={summary()}
                flavor="agent"
                renderMermaid={true}
                session={props.session}
              />
            </RowDisclosure>
          )}
        </Show>
      </Show>
      <Show when={touch() && !props.entry.railDecision}>
        <button
          class="ui-link-button agent-usage-touch"
          type="button"
          aria-label={`Usage for ${name()}`}
          onClick={preview.open}
        >
          Usage
        </button>
      </Show>
      {preview.render(() => (
        <>
          <UsageDetail
            title={`${name()} · visit ${visit().pass} · usage estimate`}
            summary={inspection.detail()?.summary ?? undefined}
            status={inspection.detail() ? undefined : inspection.status()}
          />
          <Show when={(inspection.detail()?.turns.length ?? 0) > 1}>
            <For each={inspection.detail()?.turns}>
              {(turn) => (
                <UsageRow
                  title={`Turn ${turn.number}`}
                  value={tokenLabel(turn.figures)}
                  detail={[
                    turn.provider,
                    turn.model,
                    turn.unscopedReading?.totalTokens != null &&
                    Number.isSafeInteger(turn.unscopedReading.totalTokens)
                      ? `Agent reading ${turn.unscopedReading.totalTokens.toLocaleString()} tokens · scope uncertain`
                      : "",
                  ]
                    .filter(Boolean)
                    .join(" · ")}
                />
              )}
            </For>
          </Show>
          <UsageRow
            title="Elapsed"
            value={formatElapsed(
              (timing() ? (timing()!.visit.ended ?? now()) : (visit().endedAtMs ?? now())) -
                visit().startedAtMs,
            )}
            detail={[timing()?.visit.entry, visit().reason].filter(Boolean).join(" · ")}
          />
          <For each={durations()}>
            {([kind, duration]) => <UsageRow title={kind} value={formatElapsed(duration)} />}
          </For>
          <UsageRow title="Model time" value="Unavailable" />
        </>
      ))}
    </article>
  );
}
