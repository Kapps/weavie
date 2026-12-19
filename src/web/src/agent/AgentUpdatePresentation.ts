import { type Accessor, createMemo, createSignal } from "solid-js";
import type { AgentDisplay } from "../bridge";
import type { AgentTranscriptEntry, AgentTranscriptSnapshot } from "./AgentPaneTranscriptTypes";
import { thoughtPreview } from "./AgentThoughtPreview";
import { computeSectionLabels, latestAgentTurnStartId } from "./AgentTranscriptLabels";
import {
  cardIndexes,
  emptyTranscript,
  latestResultIndex,
  shareTranscript,
} from "./AgentTranscriptSnapshot";
import { isUnowned } from "./AgentWorkflowExtents";

export type ProgressDisplay = AgentDisplay["progressDisplay"];

/** Presentation owns visible indexes; activity updates continue to address the canonical snapshot. */
export function createUpdatePresentation(
  source: Accessor<AgentTranscriptSnapshot>,
  display: Accessor<ProgressDisplay>,
  expanded: Set<string>,
) {
  const [revision, invalidate] = createSignal(0);
  const transcript = createMemo<AgentTranscriptSnapshot>((previous) => {
    revision();
    return shareTranscript(previous, presentUpdates(source(), display(), expanded));
  }, emptyTranscript);
  return {
    transcript,
    setExpanded(id: string, open: boolean): boolean {
      const snapshot = transcript();
      const index = snapshot.entryIndexes.get(id);
      if (index === undefined || snapshot.entries[index]?.kind !== "updates") return false;
      if (open) expanded.add(id);
      else expanded.delete(id);
      invalidate((value) => value + 1);
      return true;
    },
  };
}

export function presentUpdates(
  source: AgentTranscriptSnapshot,
  display: ProgressDisplay,
  expanded: ReadonlySet<string>,
): AgentTranscriptSnapshot {
  if (display === "all") return source;
  const entries: AgentTranscriptEntry[] = [];
  const pending = new Set(source.pendingRowIndexes.map((index) => source.entries[index]!.id));
  const resumed = new Map<string, number>();
  let start = 0;
  let turn: string | undefined;
  let prompt: string | undefined;
  let stage: string | undefined;
  for (let index = 0; index <= source.entries.length; index++) {
    const entry = source.entries[index];
    // A workflow stage's span is a boundary too, so one line never holds two stages' work; the rail's own rows sit
    // inside a span without ending it.
    const spanned = entry !== undefined && !isUnowned(entry);
    const boundary =
      entry !== undefined &&
      ((entry.turnKey !== undefined && turn !== undefined && entry.turnKey !== turn) ||
        (spanned && entry.visit !== stage));
    if (entry?.turnKey !== undefined) turn = entry.turnKey;
    if (spanned) stage = entry.visit;
    const promptRow = entry?.tone === "user" && entry.steer !== true ? entry : null;
    if (entry !== undefined && promptRow === null && !boundary) continue;
    const span = source.entries.slice(start, index);
    // A side conversation reports no turn of its own, so its running step says it is live.
    const live = entry === undefined && (source.turnActive || span.some(isRunning));
    foldTurn(
      span,
      { id: `updates:${prompt ?? turnAnchor(span, resumed)}`, pending, live },
      expanded,
      entries,
    );
    if (promptRow !== null) {
      entries.push(promptRow);
      prompt = promptRow.id;
    } else if (boundary) prompt = undefined;
    start = index + (promptRow === null ? 0 : 1);
  }
  return visibleTranscript(source, entries, pending);
}

/** Re-index the visible rows after a presentation has folded work or inserted its owners. */
export function visibleTranscript(
  source: AgentTranscriptSnapshot,
  entries: AgentTranscriptEntry[],
  pending: ReadonlySet<string>,
): AgentTranscriptSnapshot {
  const entryIndexes = new Map(entries.map((entry, index) => [entry.id, index]));
  const start = latestAgentTurnStartId(entries);
  const result =
    source.latestResultIndex === null ? undefined : source.entries[source.latestResultIndex];
  return {
    ...source,
    entries,
    entryIndexes,
    cardIndexes: cardIndexes(entries),
    agentTurnStartId: start,
    agentTurnStartIndex: start === null ? null : entryIndexes.get(start)!,
    latestResultIndex: (result && entryIndexes.get(result.id)) ?? latestResultIndex(entries),
    pendingRowIndexes: entries.flatMap((entry, index) => (pending.has(entry.id) ? [index] : [])),
    sectionLabels: computeSectionLabels(entries, source.turnActive),
  };
}

/** One turn with its work behind a single line, which sits above the first reply or request after that work. */
function foldTurn(
  source: readonly AgentTranscriptEntry[],
  line: { id: string; pending: ReadonlySet<string>; live: boolean },
  expanded: ReadonlySet<string>,
  output: AgentTranscriptEntry[],
): void {
  const { shown, work, at } = turnLayout(source, line.pending, line.live, "folded");
  if (work.length === 0) {
    output.push(...source);
    return;
  }
  const open = expanded.has(line.id);
  const lines = [workLine(work, line, open), ...(open ? work : [])];
  for (let index = 0; index <= source.length; index++) {
    if (index === at) output.push(...lines);
    const entry = shown.get(index);
    if (entry !== undefined) output.push(entry);
  }
}

/** The work, the rows around it, and the insertion point of the disclosure within the source. */
export function turnLayout(
  source: readonly AgentTranscriptEntry[],
  pending: ReadonlySet<string>,
  live: boolean,
  mode: ProgressDisplay,
) {
  const latestActivity = source.findLastIndex((entry) => entry.kind === "activity");
  const shown =
    mode === "folded"
      ? shownEntries(source, pending)
      : new Map(
          source.flatMap((entry, index) =>
            index === latestActivity ? [] : [[index, entry] as const],
          ),
        );
  const work = source.filter((_, index) => !shown.has(index));
  const last = source.findLastIndex((_, index) => !shown.has(index));
  const next = source.findIndex(
    (entry, index) => index > last && (pending.has(entry.id) || (last >= 0 && isReply(entry))),
  );
  const at = next >= 0 ? next : live || last === -1 ? source.length : last + 1;
  return { shown, work, at };
}

/** The entries a turn shows outside its work line, by index: all but its work, with a steer's answer in full. */
function shownEntries(
  source: readonly AgentTranscriptEntry[],
  pending: ReadonlySet<string>,
): Map<number, AgentTranscriptEntry> {
  const shown = new Map<number, AgentTranscriptEntry>();
  const last = source.findLastIndex(isWork);
  // A steer can get a progress note before its answer. Both arrive as ordinary agent messages.
  let thought = false;
  let steered = false;
  source.forEach((entry, index) => {
    if (entry.steer === true) thought = steered = true;
    if (pending.has(entry.id) || !isWork(entry)) shown.set(index, entry);
    else if (entry.kind === "thought" && thought) {
      const { thoughtCollapsed: _, ...open } = entry;
      shown.set(index, open);
    } else if (
      isReply(entry) &&
      (entry.final === true || entry.afterAnswer !== undefined || steered || index === last)
    )
      shown.set(index, entry);
    if (entry.kind === "thought" || isReply(entry)) thought = false;
  });
  return shown;
}

export function workLine(
  work: readonly AgentTranscriptEntry[],
  line: { id: string; live: boolean },
  open: boolean,
): AgentTranscriptEntry {
  const latest = work.at(-1);
  // Its work is all in one stage's span, so the line is in that span too and folds with it.
  const visit = latest?.visit;
  return {
    id: line.id,
    ...(visit === undefined ? {} : { visit }),
    ...(latest?.railFrame ? { railFrame: latest.railFrame } : {}),
    kind: "updates",
    label: line.live ? "Working" : "Worked",
    tone: "system",
    actionMessage: null,
    detailCount: work.length,
    details: [],
    status: null,
    streaming: line.live,
    summary: [
      counted(
        work.reduce((sum, entry) => sum + (entry.kind === "activity" ? entry.detailCount : 0), 0),
        "step",
      ),
      counted(work.filter((entry) => entry.kind === "thought").length, "thought"),
      counted(work.filter(isReply).length, "update"),
      counted(work.filter((entry) => entry.kind === "request").length, "request"),
    ]
      .filter((part) => part !== null)
      .join(" · "),
    text:
      line.live && latest !== undefined
        ? latest.kind === "activity"
          ? latest.summary
          : thoughtPreview(latest.text ?? "")
        : null,
    updatesOpen: open,
  };
}

const counted = (count: number, noun: string): string | null =>
  count === 0 ? null : `${count} ${noun}${count === 1 ? "" : "s"}`;

// A span with no prompt is named by its turn and by how many of that turn's spans came before it.
function turnAnchor(source: readonly AgentTranscriptEntry[], resumed: Map<string, number>): string {
  const turn = source.find((entry) => entry.turnKey !== undefined)?.turnKey ?? "";
  const earlier = resumed.get(turn) ?? 0;
  resumed.set(turn, earlier + 1);
  return `${turn}:${earlier}`;
}

/** What a turn does on the way to what it tells the user: tools, thoughts, replies and settled approvals. */
function isWork(entry: AgentTranscriptEntry): boolean {
  return (
    entry.kind === "activity" ||
    entry.kind === "thought" ||
    isReply(entry) ||
    // An answered question stays: it is something the agent and the user said to each other.
    (entry.kind === "request" &&
      entry.status !== "pending" &&
      entry.actionMessage?.type !== "input-requested")
  );
}

function isRunning(entry: AgentTranscriptEntry): boolean {
  return entry.streaming || (entry.kind === "activity" && entry.status !== null);
}

function isReply(entry: AgentTranscriptEntry): boolean {
  return entry.kind === "message" && entry.tone === "assistant";
}
