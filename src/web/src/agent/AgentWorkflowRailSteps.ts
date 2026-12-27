import type { AgentWorkflowVisitRow } from "../bridge";
import type { AgentTranscriptEntry } from "./AgentPaneTranscriptTypes";
import { leaf, visitKey } from "./AgentWorkflowExtents";

/** Whether `visit` has ended, however it ended. */
export const finished = (visit: AgentWorkflowVisitRow): boolean =>
  visit.state === "done" ||
  visit.state === "skipped" ||
  visit.state === "left" ||
  visit.state === "cancelled";

export const keyOf = (visit: AgentWorkflowVisitRow): string => visitKey(visit.run, visit.id);

/**
 * The visits that hold steps and so are drawn as a label over them: a group or task list that ran, and any visit with
 * a stage inside it. Their own rows are their decisions, each a step inside them.
 */
export function holdingVisits(entries: readonly AgentTranscriptEntry[]): Set<string> {
  const holding = new Set<string>();
  for (const entry of entries) {
    const visit = entry.kind === "stage" ? entry.workflowVisit : undefined;
    if (visit === undefined) continue;
    if (!leaf(visit) && visit.state !== "skipped") holding.add(keyOf(visit));
    if (visit.parent !== 0) holding.add(visitKey(visit.run, visit.parent));
  }
  return holding;
}

/** The fold key of a group's `nth` decision. */
export const decisionKey = (group: string, nth: number): string => `${group}#${nth}`;

/** The group a fold key's decision belongs to, or null when the key is a stage's own. */
export const decisionGroup = (key: string): string | null =>
  key.includes("#") ? key.slice(0, key.indexOf("#")) : null;

/** One run of a group's own rows: the question of its `if` or `then`, and the answer. */
export interface RailDecision {
  key: string;
  group: string;
  visit: AgentWorkflowVisitRow;
  first: number;
  /** Whether a stage of its run has started since. */
  passed: boolean;
  /** Whether the group still waits on it. */
  live: boolean;
  /** Whether it is the group's latest decision, the one the group's recorded answer is to. */
  latest: boolean;
}

/** Each run of a group's own rows as one decision: the entry indexes it covers, by index. */
export function railDecisions(
  entries: readonly AgentTranscriptEntry[],
  holding: ReadonlySet<string>,
): Map<number, RailDecision> {
  const visits = new Map<string, AgentWorkflowVisitRow>();
  const lastStage = new Map<string, number>();
  entries.forEach((entry, index) => {
    if (entry.kind !== "stage" || !entry.workflowVisit) return;
    visits.set(keyOf(entry.workflowVisit), entry.workflowVisit);
    lastStage.set(entry.workflowVisit.run, index);
  });
  const byIndex = new Map<number, RailDecision>();
  const counts = new Map<string, number>();
  const newest = new Map<string, RailDecision>();
  const last = new Map<string, number>();
  entries.forEach((entry, index) => {
    const visit = entry.visit === undefined ? undefined : visits.get(entry.visit);
    if (visit === undefined || !holding.has(entry.visit!)) return;
    const group = keyOf(visit);
    const open = byIndex.get(index - 1);
    if (open?.group === group) {
      byIndex.set(index, open);
    } else {
      const nth = (counts.get(group) ?? 0) + 1;
      counts.set(group, nth);
      const earlier = newest.get(group);
      if (earlier !== undefined) earlier.latest = false;
      const decision = {
        key: decisionKey(group, nth),
        group,
        visit,
        first: index,
        passed: false,
        live: false,
        latest: true,
      };
      newest.set(group, decision);
      byIndex.set(index, decision);
    }
    last.set(byIndex.get(index)!.key, index);
  });
  for (const decision of new Set(byIndex.values())) {
    decision.passed = lastStage.get(decision.visit.run)! > last.get(decision.key)!;
    decision.live = !finished(decision.visit) && !decision.passed;
  }
  return byIndex;
}

/** A summary's outcome: the first sentence of its first line, ending where the next one starts with a capital. */
export const headline = (summary: string): string =>
  (summary.split("\n", 1)[0] ?? "").split(/(?<=[.!?])\s+(?=[A-Z"'`(])/, 1)[0] ?? "";
