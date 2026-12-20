import type { AgentWorkflowVisitRow } from "../bridge";
import type { AgentPaneConversationRows } from "./AgentPaneConversationRows";
import type { AgentTranscriptEntry } from "./AgentPaneTranscriptTypes";
import { isStructuredInput } from "./input-questions";

export type WorkflowJournal = Pick<
  AgentPaneConversationRows,
  "positions" | "resolutions" | "runEnds"
>;

/** The end of each visit's place on the rail, even when its conversation never sees the next prompt. */
function visitEnds(
  stages: ReadonlyMap<string, AgentTranscriptEntry>,
  journal: WorkflowJournal,
): Map<string, number> {
  const next = new Map(journal.runEnds);
  const ends = new Map<string, number>();
  for (const [key, entry] of [...stages].reverse()) {
    const run = entry.workflowVisit!.run;
    const end = next.get(run);
    if (end !== undefined) ends.set(key, end);
    const position = journal.positions.get(entry.id);
    if (position !== undefined) next.set(run, position);
  }
  return ends;
}

/** Keep a late exchange where the answer arrived, so it never follows a later prompt down the transcript. */
export function carryWorkflowQuestions(
  entries: AgentTranscriptEntry[],
  hidden: readonly AgentTranscriptEntry[],
  carried: readonly AgentTranscriptEntry[],
  pending: Set<string>,
  stages: ReadonlyMap<string, AgentTranscriptEntry>,
  journal: WorkflowJournal,
): void {
  const stageOf = (row: AgentTranscriptEntry): AgentWorkflowVisitRow | undefined =>
    row.visit === undefined ? undefined : stages.get(row.visit)?.workflowVisit;
  const ends = visitEnds(stages, journal);
  const late = new Set<string>();
  const insertions: { row: AgentTranscriptEntry; position: number }[] = [];
  const question = (row: AgentTranscriptEntry, visible: boolean) => {
    if (!isStructuredInput(row.actionMessage) || !row.visit) return;
    const stage = stageOf(row);
    const position = journal.resolutions.get(row.id);
    const end = ends.get(row.visit);
    if (!stage || position === undefined || end === undefined || position < end) return;
    if (row.status === "accepted") late.add(row.id);
    else if (row.status !== "cancelled") return;
    if (visible) return;
    const summary = { ...row, fromStage: stage.stage };
    if (row.status === "cancelled") {
      const ended = journal.runEnds.get(stage.run);
      summary.closedReason =
        ended !== undefined && ended <= position
          ? "The workflow ended before you answered."
          : "This question closed before you answered.";
    }
    insertions.push({ row: summary, position });
  };
  // A shared conversation can answer in another step. Either step may be open independently.
  for (const row of entries) question(row, true);
  for (const row of hidden) question(row, false);
  for (const row of hidden) {
    if (!row.afterAnswer || !late.has(row.afterAnswer)) continue;
    const stage = stageOf(row)!;
    insertions.push({
      row: { ...row, fromStage: stage.stage },
      position: journal.positions.get(row.id)!,
    });
  }
  if (insertions.length) {
    insertions.sort((a, b) => a.position - b.position);
    let index = 0;
    for (const { row, position } of insertions) {
      while (index < entries.length) {
        const entry = entries[index]!;
        const at = journal.resolutions.get(entry.id) ?? journal.positions.get(entry.id);
        if (pending.has(entry.id) || (at !== undefined && at > position)) break;
        index++;
      }
      entries.splice(index++, 0, row);
    }
  }

  if (!carried.length) return;
  const pendingPosition = (row: AgentTranscriptEntry): number =>
    row.kind === "request"
      ? journal.positions.get(row.id)!
      : Math.max(...row.pendingEntries!.map(pendingPosition));
  const end = entries.length;
  const visible = entries.flatMap((row, index) =>
    pending.has(row.id) ? [{ index, order: pendingPosition(row) }] : [],
  );
  const waiting = carried.map((row) => ({ row, order: pendingPosition(row) }));
  // Insert from the end so each visible row's original index remains valid.
  for (const { row, order } of waiting.sort((a, b) => b.order - a.order)) {
    const stage = stageOf(row);
    const card =
      stage && isStructuredInput(row.actionMessage) ? { ...row, fromStage: stage.stage } : row;
    entries.splice(visible.find((next) => next.order > order)?.index ?? end, 0, card);
    pending.add(row.id);
  }
}
