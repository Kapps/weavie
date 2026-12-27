import type { AgentWorkflowVisitRow } from "../bridge";
import { findingRowsOf } from "./AgentPaneBlocks";
import type {
  AgentRailFrame,
  AgentTranscriptEntry,
  AgentTranscriptSnapshot,
} from "./AgentPaneTranscriptTypes";
import { computeSectionLabels } from "./AgentTranscriptLabels";
import { cardIndexes, latestResultIndex } from "./AgentTranscriptSnapshot";
import { leaf, visitKey } from "./AgentWorkflowExtents";
import { carryWorkflowQuestions, type WorkflowJournal } from "./AgentWorkflowQuestions";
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
  journal: WorkflowJournal;
}

/**
 * The stages that may fold: each finished one a later stage has started after, a group deciding its `if` included, or
 * whose group has asked its question since, or any finished one once its run ended; and each decision a stage has
 * started after, or any once its run ended. A skipped stage folds only the question and answer that skipped it, when it
 * had one.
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
  const at = new Map<AgentWorkflowVisitRow, number>();
  entries.forEach((entry, index) => {
    if (entry.kind === "stage" && entry.workflowVisit) at.set(entry.workflowVisit, index);
  });
  const visits = [...at.keys()];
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
  const decisions = [...new Set(railDecisions(entries, holdingVisits(entries)).values())];
  const asked = (visit: AgentWorkflowVisitRow) =>
    decisions.some(
      (decision) =>
        decision.visit.run === visit.run &&
        decision.visit.id < visit.id &&
        decision.first > at.get(visit)!,
    );
  const stages = visits
    .filter(
      (visit) =>
        finished(visit) &&
        (visit.state !== "skipped" || stamped.has(keyOf(visit))) &&
        (ended.has(visit.run) ||
          (latest.get(visit.run) ?? 0) > last.get(keyOf(visit))! ||
          asked(visit)),
    )
    .map(keyOf);
  const answered = decisions
    .filter((decision) => decision.passed || ended.has(decision.visit.run))
    .map((decision) => decision.key);
  return new Set([...stages, ...answered]);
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
  const concealed = (key: string) => folded(key) || hidden(key);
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
  const undrawn: AgentTranscriptEntry[] = [];
  const frames = new Map<string, AgentRailFrame>();
  const add = (
    entry: AgentTranscriptEntry,
    waiting: boolean,
    frame: AgentRailFrame | undefined,
  ) => {
    if (waiting) pending.add(entry.id);
    entries.push(frame === undefined ? entry : decorate(entry, { railFrame: frame }));
  };

  // The rows of a stage that works in its own conversation, and which of them wait on the user.
  const rowsElsewhere = (visit: AgentWorkflowVisitRow) => {
    const conversation = visit.ownConversation && leaf(visit) ? view.conversation(visit) : null;
    const waiting = new Set(conversation?.pendingRowIndexes);
    const rows = conversation?.entries.map((row, index) => ({ row, waiting: waiting.has(index) }));
    return rows?.filter(({ row }) => row.visit === keyOf(visit)) ?? [];
  };
  const stageRow = (visit: AgentWorkflowVisitRow, row: AgentTranscriptEntry) =>
    decorate(row, { turnId: stageTurn(keyOf(visit), row.turnId) });

  // A question closes the step before its row, whose findings then head the question's box: the answer rests on them.
  // When two questions follow one step, the first box shown has them.
  const heading = new Set<AgentWorkflowVisitRow>();
  const addFindings = (
    asking: AgentWorkflowVisitRow,
    index: number,
    frame: AgentRailFrame | undefined,
  ): void => {
    const step = snapshot.entries
      .slice(0, index)
      .flatMap(({ workflowVisit }) => (workflowVisit === undefined ? [] : [workflowVisit]))
      .findLast((visit) => visit.state !== "skipped" && !holding.has(keyOf(visit)));
    if (step?.run !== asking.run || !concealed(keyOf(step)) || heading.has(step)) return;
    heading.add(step);
    const rows = [
      ...rowsElsewhere(step).map(({ row }) => stageRow(step, row)),
      ...(owned.get(keyOf(step)) ?? []).map((row) => snapshot.entries[row]!),
    ];
    for (const row of rows)
      if (row.findingRows) add(decorate(row, { visit: keyOf(asking), asked: true }), false, frame);
  };

  const drawStage = (entry: AgentTranscriptEntry, index: number): void => {
    const visit = entry.workflowVisit!;
    const key = keyOf(visit);
    const elsewhere = rowsElsewhere(visit);
    const hiddenStage = hidden(key);
    const drawn = state(key, !finished(visit));
    if (hiddenStage || drawn === "folded")
      for (const { row, waiting } of elsewhere) {
        if (waiting) carried.push(stageRow(visit, row));
        else if (row.kind === "request" || row.afterAnswer) undrawn.push(stageRow(visit, row));
      }
    if (hiddenStage) return;
    const early = (owned.get(key) ?? []).filter((row) => row < index);
    const label = holding.has(key);
    const content = owned.has(key) || (label ? parents.has(key) : elsewhere.length > 0);
    const findings = findingRowsOf(elsewhere.map(({ row }) => row)).length;
    const frame: AgentRailFrame | undefined =
      !label && drawn !== "folded" && (content || drawn === "live")
        ? { head: entry.id, tone: tone(visit) }
        : undefined;
    if (frame !== undefined) frames.set(key, frame);
    add(
      decorate(entry, {
        railDepth: depth(key),
        railState: drawn,
        ...(findings ? { findingCount: findings + entry.findingCount! } : {}),
        // Its own rows are its decisions, which carry their marks.
        ...(label ? { railLabel: true, fromYou: 0, findingCount: 0 } : {}),
        ...(content ? {} : { railEmpty: true }),
        ...(content && view.folded.has(key) ? { railFold: key } : {}),
      }),
      remainingPending.delete(index),
      frame,
    );
    if (drawn === "folded") return;
    const first = owned.get(key)?.[0];
    if (!label && first !== undefined && snapshot.entries[first]!.asked)
      addFindings(visit, index, frame);
    for (const row of early) add(snapshot.entries[row]!, remainingPending.delete(row), frame);
    // A stage working elsewhere brings its conversation's rows in after its own while they show.
    for (const { row, waiting } of elsewhere) add(stageRow(visit, row), waiting, frame);
  };

  const drawDecision = (decision: RailDecision, index: number): AgentRailFrame | null => {
    const group = rows.get(decision.group)!;
    const { visit } = decision;
    if (concealed(decision.group)) return null;
    const id = `${group.id}#${decision.key.slice(decision.key.indexOf("#") + 1)}`;
    const drawn = state(decision.key, decision.live);
    // Asking the user, it is framed like any open step; its head says it needs them.
    const working = decision.live && visit.state !== "asking";
    const frame: AgentRailFrame = { head: id, tone: working ? tone(visit) : "past" };
    if (decision.first === index) {
      const own = snapshot.entries.filter((_, row) => decisions.get(row) === decision);
      add(
        decorate(group, {
          id,
          railDecision: true,
          // The group records one answer, its latest decision's.
          railAnswer: decision.latest && !decision.live ? visit.reason : "",
          railDepth: depth(decision.group) + 1,
          railState: drawn,
          fromYou: own.filter((row) => row.submissionId !== undefined && !row.fromPeer).length,
          findingCount: findingRowsOf(own).length,
          ...(view.folded.has(decision.key) ? { railFold: decision.key } : {}),
        }),
        false,
        drawn === "folded" ? undefined : frame,
      );
      if (drawn !== "folded") addFindings(visit, index, frame);
    }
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
      else undrawn.push(entry);
    } else if (index >= at.get(key)! && !concealed(key))
      add(entry, remainingPending.delete(index), frames.get(key));
    else if (index >= at.get(key)! && (entry.kind === "request" || entry.afterAnswer))
      undrawn.push(entry);
  });

  for (const index of remainingPending) carried.push(snapshot.entries[index]!);
  if (carried.length || undrawn.length)
    carryWorkflowQuestions(entries, undrawn, carried, pending, rows, view.journal);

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
