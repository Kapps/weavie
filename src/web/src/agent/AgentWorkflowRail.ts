import type { AgentWorkflowVisitRow } from "../bridge";
import type { AgentTranscriptEntry, AgentTranscriptSnapshot } from "./AgentPaneTranscriptTypes";
import { computeSectionLabels } from "./AgentTranscriptLabels";
import { cardIndexes, latestResultIndex } from "./AgentTranscriptSnapshot";
import { visitKey } from "./AgentWorkflowExtents";

/** How the rail is drawn: which stages are folded, which of those the user opened, and each stage's own conversation. */
export interface AgentWorkflowRailView {
  /** The stages folded to their row; empty when the user turned folding off. */
  folded: ReadonlySet<string>;
  /** The folded stages the user opened. */
  opened: ReadonlySet<string>;
  /** The transcript of the conversation a stage worked in when not the session's own, or null when there is none. */
  conversation: (visit: AgentWorkflowVisitRow) => AgentTranscriptSnapshot | null;
}

const finished = (visit: AgentWorkflowVisitRow): boolean =>
  visit.state === "done" ||
  visit.state === "skipped" ||
  visit.state === "left" ||
  visit.state === "cancelled";

const leaf = (visit: AgentWorkflowVisitRow): boolean =>
  visit.kind === "work" || visit.kind === "task";

/**
 * The stages that may fold: each finished one a later stage has started after, a group deciding its `if` included, or
 * any finished one once its run ended. A skipped stage folds only the question and answer that skipped it, when it had one.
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
    const key = visitKey(visit.run, visit.id);
    last.set(key, Math.max(last.get(key) ?? visit.id, visit.id));
    latest.set(visit.run, Math.max(latest.get(visit.run) ?? 0, visit.id));
    const parent = visitKey(visit.run, visit.parent);
    if (visit.parent !== 0) last.set(parent, Math.max(last.get(parent) ?? 0, last.get(key)!));
  }
  return new Set(
    visits
      .filter(
        (visit) =>
          finished(visit) &&
          (visit.state !== "skipped" || stamped.has(visitKey(visit.run, visit.id))) &&
          (ended.has(visit.run) ||
            (latest.get(visit.run) ?? 0) > last.get(visitKey(visit.run, visit.id))!),
      )
      .map((visit) => visitKey(visit.run, visit.id)),
  );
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
  const copy = copies.get(key) ?? { ...entry, ...fields };
  copies.set(key, copy);
  return copy;
}

/**
 * The transcript with its run's rail drawn: each stage's row at its depth; a folded stage as its row alone, and the
 * groups and task lists inside a folded one with it; an opened folded stage's rows on its panel; and a stage working in
 * its own conversation followed by that conversation's rows while it works or stays open.
 */
export function composeRail(
  snapshot: AgentTranscriptSnapshot,
  view: AgentWorkflowRailView,
): AgentTranscriptSnapshot {
  const visits = new Map<string, AgentWorkflowVisitRow>();
  for (const entry of snapshot.entries)
    if (entry.kind === "stage" && entry.workflowVisit)
      visits.set(visitKey(entry.workflowVisit.run, entry.workflowVisit.id), entry.workflowVisit);
  if (visits.size === 0) return snapshot;

  const holder = (key: string): string | null => {
    const visit = visits.get(key);
    return visit === undefined || visit.parent === 0 ? null : visitKey(visit.run, visit.parent);
  };
  const folded = (key: string) => view.folded.has(key) && !view.opened.has(key);
  const hidden = (key: string): boolean => {
    for (let at = holder(key); at !== null; at = holder(at)) if (folded(at)) return true;
    return false;
  };
  const depth = (key: string): number => {
    let levels = 0;
    for (let at = holder(key); at !== null; at = holder(at)) levels += 1;
    return levels;
  };

  const entries: AgentTranscriptEntry[] = [];
  const pending: number[] = [];
  const add = (entry: AgentTranscriptEntry, waiting: boolean) => {
    if (waiting) pending.push(entries.length);
    entries.push(entry);
  };
  const ownPending = new Set(snapshot.pendingRowIndexes);
  snapshot.entries.forEach((entry, index) => {
    if (entry.kind === "stage" && entry.workflowVisit) {
      const visit = entry.workflowVisit;
      const key = visitKey(visit.run, visit.id);
      if (hidden(key)) return;
      const state = !finished(visit)
        ? "live"
        : folded(key)
          ? "folded"
          : view.folded.has(key)
            ? "opened"
            : "open";
      add(decorate(entry, { railDepth: depth(key), railState: state }), ownPending.has(index));
      // A stage working elsewhere brings its conversation's rows in after its own while they show.
      const conversation =
        visit.ownConversation && leaf(visit) && state !== "folded"
          ? view.conversation(visit)
          : null;
      if (conversation === null) return;
      const waiting = new Set(conversation.pendingRowIndexes);
      conversation.entries.forEach((row, at) => {
        if (row.visit === key)
          add(
            decorate(row, {
              turnId: stageTurn(key, row.turnId),
              ...(view.folded.has(key) ? { railPanel: true } : {}),
            }),
            waiting.has(at),
          );
      });
      return;
    }
    if (entry.visit !== undefined && (folded(entry.visit) || hidden(entry.visit))) return;
    const onPanel = entry.visit !== undefined && view.folded.has(entry.visit);
    add(onPanel ? decorate(entry, { railPanel: true }) : entry, ownPending.has(index));
  });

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
    pendingRowIndexes: pending,
    sectionLabels: computeSectionLabels(entries, snapshot.turnActive),
  };
}
