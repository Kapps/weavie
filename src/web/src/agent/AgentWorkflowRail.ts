import type { AgentWorkflowVisitRow } from "../bridge";
import type {
  AgentRailFrame,
  AgentTranscriptEntry,
  AgentTranscriptSnapshot,
} from "./AgentPaneTranscriptTypes";
import { computeSectionLabels } from "./AgentTranscriptLabels";
import { cardIndexes, latestResultIndex } from "./AgentTranscriptSnapshot";
import { leaf, visitKey } from "./AgentWorkflowExtents";
import {
  finished,
  holdingVisits,
  keyOf,
  type RailDecision,
  railDecisions,
} from "./AgentWorkflowRailSteps";

/** How the rail is drawn: which stages are folded, which of those the user opened, and each stage's own conversation. */
export interface AgentWorkflowRailView {
  /** The stages and decisions folded to their row; empty when the user turned folding off. */
  folded: ReadonlySet<string>;
  /** The folded ones the user opened. */
  opened: ReadonlySet<string>;
  /** The transcript of the conversation a stage worked in when not the session's own, or null when there is none. */
  conversation: (visit: AgentWorkflowVisitRow) => AgentTranscriptSnapshot | null;
  /** Journal position of the newest pending request the row holds, across conversations. */
  pendingPosition: (entry: AgentTranscriptEntry) => number;
}

/**
 * The stages that may fold: each finished one a later stage has started after, a group deciding its `if` included, or
 * any finished one once its run ended; and each decision a group no longer waits on. A skipped stage folds only the
 * question and answer that skipped it, when it had one.
 */
export function foldableStages(entries: readonly AgentTranscriptEntry[]): Set<string> {
  const ended = new Set(
    entries.flatMap((entry) =>
      entry.workflowRun &&
      (entry.workflowRun.state === "done" || entry.workflowRun.state === "cancelled")
        ? [entry.workflowRun.id]
        : [],
    ),
  );
  const visits = entries.flatMap((entry) =>
    entry.kind === "stage" && entry.workflowVisit ? [entry.workflowVisit] : [],
  );
  const stamped = new Set(
    entries.flatMap((entry) => (entry.visit === undefined ? [] : [entry.visit])),
  );
  // A visit's descendants come right after it, so a stage started later is any visit past its last descendant.
  const last = new Map<string, number>();
  const latest = new Map<string, number>();
  for (const visit of [...visits].sort((a, b) => b.id - a.id)) {
    const key = keyOf(visit);
    last.set(key, Math.max(last.get(key) ?? visit.id, visit.id));
    latest.set(visit.run, Math.max(latest.get(visit.run) ?? 0, visit.id));
    const parent = visitKey(visit.run, visit.parent);
    if (visit.parent !== 0) last.set(parent, Math.max(last.get(parent) ?? 0, last.get(key)!));
  }
  const stages = visits
    .filter(
      (visit) =>
        finished(visit) &&
        (visit.state !== "skipped" || stamped.has(keyOf(visit))) &&
        (ended.has(visit.run) || (latest.get(visit.run) ?? 0) > last.get(keyOf(visit))!),
    )
    .map(keyOf);
  const decisions = [...new Set(railDecisions(entries, holdingVisits(entries)).values())]
    .filter((decision) => !decision.live)
    .map((decision) => decision.key);
  return new Set([...stages, ...decisions]);
}

/** A turn of stage `visit`'s own conversation, kept apart from main's turns, whose ids it may share. */
export const stageTurn = (visit: string, turnId: string | undefined): string =>
  `${visit}:${turnId ?? ""}`;

// A decorated copy per entry and decoration, so a row keeps its identity while it is drawn the same way.
const decorated = new WeakMap<AgentTranscriptEntry, Map<string, AgentTranscriptEntry>>();

function decorate(
  entry: AgentTranscriptEntry,
  fields: Partial<AgentTranscriptEntry>,
): AgentTranscriptEntry {
  const key = JSON.stringify(fields);
  const copies = decorated.get(entry) ?? new Map<string, AgentTranscriptEntry>();
  decorated.set(entry, copies);
  // Copies accessors, never their values, so a card's live state stays live in its decorated copy.
  const copy =
    copies.get(key) ??
    (Object.defineProperties(
      {},
      {
        ...Object.getOwnPropertyDescriptors(entry),
        ...Object.getOwnPropertyDescriptors(fields),
      },
    ) as AgentTranscriptEntry);
  copies.set(key, copy);
  return copy;
}

const tone = (visit: AgentWorkflowVisitRow): AgentRailFrame["tone"] =>
  finished(visit)
    ? "past"
    : visit.state === "asking"
      ? "asking"
      : visit.state === "paused"
        ? "paused"
        : "live";

/**
 * The transcript with its run's rail drawn. A stage's row sits at its depth; a folded one is its row alone, and what a
 * folded group holds goes with it. A stage that shows its rows heads a frame around them: the working one, and a
 * finished one that is open. A group or task list is a label over its steps, and each run of its own rows is a
 * decision step inside it. A stage working in its own conversation is followed by that conversation's rows.
 */
export function composeRail(
  snapshot: AgentTranscriptSnapshot,
  view: AgentWorkflowRailView,
): AgentTranscriptSnapshot {
  const visits = new Map<string, AgentWorkflowVisitRow>();
  const rows = new Map<string, AgentTranscriptEntry>();
  const at = new Map<string, number>();
  snapshot.entries.forEach((entry, index) => {
    if (entry.kind !== "stage" || !entry.workflowVisit) return;
    const key = keyOf(entry.workflowVisit);
    visits.set(key, entry.workflowVisit);
    rows.set(key, entry);
    at.set(key, index);
  });
  if (visits.size === 0) return snapshot;

  const holder = (key: string): string | null => {
    const visit = visits.get(key);
    return visit === undefined || visit.parent === 0 ? null : visitKey(visit.run, visit.parent);
  };
  const folded = (key: string) => view.folded.has(key) && !view.opened.has(key);
  const hidden = (key: string): boolean => {
    for (let up = holder(key); up !== null; up = holder(up)) if (folded(up)) return true;
    return false;
  };
  const depth = (key: string): number => {
    let levels = 0;
    for (let up = holder(key); up !== null; up = holder(up)) levels += 1;
    return levels;
  };
  const state = (key: string, live: boolean): NonNullable<AgentTranscriptEntry["railState"]> =>
    live ? "live" : folded(key) ? "folded" : view.folded.has(key) ? "opened" : "open";

  const holding = holdingVisits(snapshot.entries);
  const decisions = railDecisions(snapshot.entries, holding);
  // Each stage's own rows. A BTW card asked just before a stage is one of them too.
  const owned = new Map<string, number[]>();
  const parents = new Set<string>();
  snapshot.entries.forEach((entry, index) => {
    if (entry.kind === "stage" && entry.workflowVisit) {
      const up = holder(keyOf(entry.workflowVisit));
      if (up !== null) parents.add(up);
    } else if (entry.visit !== undefined && visits.has(entry.visit)) {
      const rows = owned.get(entry.visit) ?? [];
      rows.push(index);
      owned.set(entry.visit, rows);
    }
  });

  const entries: AgentTranscriptEntry[] = [];
  const pending = new Set<string>();
  const remainingPending = new Set(snapshot.pendingRowIndexes);
  const carried: AgentTranscriptEntry[] = [];
  const frames = new Map<string, AgentRailFrame>();
  const add = (
    entry: AgentTranscriptEntry,
    waiting: boolean,
    frame: AgentRailFrame | undefined,
  ) => {
    if (waiting) pending.add(entry.id);
    entries.push(frame === undefined ? entry : decorate(entry, { railFrame: frame }));
  };

  const drawStage = (entry: AgentTranscriptEntry, index: number): void => {
    const visit = entry.workflowVisit!;
    const key = keyOf(visit);
    const conversation = visit.ownConversation && leaf(visit) ? view.conversation(visit) : null;
    const stageRow = (row: AgentTranscriptEntry) =>
      decorate(row, { turnId: stageTurn(key, row.turnId) });
    const hiddenStage = hidden(key);
    const drawn = state(key, !finished(visit));
    if (conversation && (hiddenStage || drawn === "folded")) {
      for (const index of conversation.pendingRowIndexes) {
        const row = conversation.entries[index]!;
        if (row.visit === key) carried.push(stageRow(row));
      }
    }
    if (hiddenStage) return;
    const early = (owned.get(key) ?? []).filter((row) => row < index);
    const own = conversation?.entries.some((row) => row.visit === key) ?? false;
    const label = holding.has(key);
    const content = label ? parents.has(key) || owned.has(key) : owned.has(key) || own;
    const frame: AgentRailFrame | undefined =
      !label && drawn !== "folded" && (content || drawn === "live")
        ? { head: entry.id, tone: tone(visit) }
        : undefined;
    if (frame !== undefined) frames.set(key, frame);
    add(
      decorate(entry, {
        railDepth: depth(key),
        railState: drawn,
        ...(label ? { railLabel: true } : {}),
        ...(content ? {} : { railEmpty: true }),
        ...(content && view.folded.has(key) ? { railFold: key } : {}),
      }),
      remainingPending.delete(index),
      frame,
    );
    if (drawn === "folded") return;
    for (const row of early) add(snapshot.entries[row]!, remainingPending.delete(row), frame);
    if (conversation === null) return;
    // A stage working elsewhere brings its conversation's rows in after its own while they show.
    const waiting = new Set(conversation.pendingRowIndexes);
    conversation.entries.forEach((row, position) => {
      if (row.visit === key) add(stageRow(row), waiting.has(position), frame);
    });
  };

  const drawDecision = (decision: RailDecision, index: number): AgentRailFrame | null => {
    const group = rows.get(decision.group)!;
    const visit = group.workflowVisit!;
    if (folded(decision.group) || hidden(decision.group)) return null;
    const id = `${group.id}#${decision.key.slice(decision.key.indexOf("#") + 1)}`;
    const drawn = state(decision.key, decision.live);
    const frame: AgentRailFrame = { head: id, tone: decision.live ? tone(visit) : "past" };
    if (decision.first === index)
      add(
        decorate(group, {
          id,
          railDecision: true,
          // The group records one answer, its latest decision's.
          railAnswer: decision.latest && !decision.live ? visit.reason : "",
          railDepth: depth(decision.group) + 1,
          railState: drawn,
          fromYou: 0,
          findingCount: 0,
          ...(view.folded.has(decision.key) ? { railFold: decision.key } : {}),
        }),
        false,
        drawn === "folded" ? undefined : frame,
      );
    return drawn === "folded" ? null : frame;
  };

  snapshot.entries.forEach((entry, index) => {
    const key = entry.visit;
    const decision = decisions.get(index);
    if (entry.kind === "stage" && entry.workflowVisit) drawStage(entry, index);
    else if (key === undefined || !visits.has(key))
      add(entry, remainingPending.delete(index), undefined);
    else if (decision !== undefined) {
      const frame = drawDecision(decision, index);
      if (frame !== null) add(entry, remainingPending.delete(index), frame);
    } else if (index >= at.get(key)! && !folded(key) && !hidden(key))
      add(entry, remainingPending.delete(index), frames.get(key));
  });

  for (const index of remainingPending) carried.push(snapshot.entries[index]!);
  // Carry each folded control to the end, ahead of any newer visible request.
  if (carried.length) {
    const end = entries.length;
    const visible = entries.flatMap((row, index) =>
      pending.has(row.id) ? [{ index, order: view.pendingPosition(row) }] : [],
    );
    const waiting = carried.map((row) => ({ row, order: view.pendingPosition(row) }));
    // Insert from the end so each visible row's original index remains valid.
    for (const { row, order } of waiting.sort((a, b) => b.order - a.order)) {
      entries.splice(visible.find((next) => next.order > order)?.index ?? end, 0, row);
      pending.add(row.id);
    }
  }

  const entryIndexes = new Map(entries.map((entry, index) => [entry.id, index]));
  return {
    ...snapshot,
    entries,
    entryIndexes,
    agentTurnStartIndex:
      snapshot.agentTurnStartId === null
        ? null
        : (entryIndexes.get(snapshot.agentTurnStartId) ?? null),
    cardIndexes: cardIndexes(entries),
    latestResultIndex: latestResultIndex(entries),
    pendingRowIndexes: Array.from(pending, (id) => entryIndexes.get(id)!).sort((a, b) => a - b),
    sectionLabels: computeSectionLabels(entries, snapshot.turnActive),
  };
}
