import type { AgentPaneUpdate } from "../bridge";
import { entry } from "./AgentPaneEntry";
import { paneTurnIdentity } from "./AgentPaneIdentity";
import type { AgentTranscriptEntry } from "./AgentPaneTranscriptTypes";

const runRow = "workflow-run";
const visitRow = "workflow-visit";

/** A visit's key across runs: its run, then its number. */
export const visitKey = (run: string, visit: number): string => `${run}/${visit}`;

/** Whether `message` is a turn a workflow run sent, which the transcript never shows as a prompt. */
export function isWorkflowPrompt(message: AgentPaneUpdate): boolean {
  return (
    (message.type === "user-message" || message.type === "user-command") &&
    message.origin?.kind === "workflow"
  );
}

/**
 * One conversation's workflow rail as the transcript walks it: the run's title and each stage's row where it is first
 * reached, and which stage visit each turn belongs to. A stage in this conversation owns the turns from its own turn to
 * the next stage's; one in another conversation ends that span once the turn under way completes.
 */
export class AgentWorkflowExtents {
  private readonly runs = new Map<string, AgentPaneUpdate>();
  private readonly visits = new Map<string, AgentPaneUpdate>();
  private readonly shown = new Set<string>();
  private readonly turnVisits = new Map<string, string>();
  private readonly stages = new Map<string, AgentTranscriptEntry>();
  private current: string | null = null;
  private endsWithTurn = false;
  private inTurn = false;

  constructor(messages: readonly AgentPaneUpdate[]) {
    for (const message of messages) {
      if (message.type === runRow && message.run) this.runs.set(message.run.id, message);
      if (message.type === visitRow && message.visit)
        this.visits.set(visitKey(message.visit.run, message.visit.id), message);
    }
  }

  /** The rows `message` reaches first: its run's title, then its stage's; and the span it opens, ends or extends. */
  enter(message: AgentPaneUpdate, sequence: number): AgentTranscriptEntry[] {
    const opened: AgentTranscriptEntry[] = [];
    const origin = message.origin?.kind === "workflow" ? message.origin : null;
    if (origin !== null && isWorkflowPrompt(message)) {
      this.title(origin.run, sequence, opened);
      const key = origin.visit > 0 ? visitKey(origin.run, origin.visit) : null;
      if (origin.purpose === "stage" && key !== null) this.stage(key, sequence, opened);
      this.current = origin.purpose === "summary" || origin.purpose === "notice" ? null : key;
      this.endsWithTurn = false;
    } else if (message.type === runRow && message.run) {
      this.title(message.run.id, sequence, opened);
    } else if (message.type === visitRow && message.visit) {
      const visit = message.visit;
      this.title(visit.run, sequence, opened);
      this.stage(visitKey(visit.run, visit.id), sequence, opened);
      // A stage working elsewhere ends this conversation's span, at the end of the turn under way.
      if (visit.ownConversation && (visit.kind === "work" || visit.kind === "task")) {
        if (this.inTurn) this.endsWithTurn = true;
        else this.current = null;
      }
    }
    this.turn(message);
    return opened;
  }

  private turn(message: AgentPaneUpdate): void {
    const turnKey = paneTurnIdentity(message);
    if (message.type === "turn-completed") {
      this.inTurn = false;
      if (this.endsWithTurn) this.current = null;
      this.endsWithTurn = false;
      return;
    }
    if (
      message.type === "turn-started" ||
      message.type === "user-message" ||
      message.type === "user-command"
    )
      this.inTurn = true;
    if (turnKey !== null && this.current !== null && !this.turnVisits.has(turnKey))
      this.turnVisits.set(turnKey, this.current);
  }

  private title(run: string, sequence: number, opened: AgentTranscriptEntry[]): void {
    const row = this.runs.get(run);
    if (row === undefined || this.shown.has(row.itemId!)) return;
    this.shown.add(row.itemId!);
    opened.push({
      ...entry(row, sequence, "run", "system", row.run!.workflow, null),
      workflowRun: row.run!,
    });
  }

  private stage(key: string, sequence: number, opened: AgentTranscriptEntry[]): void {
    const row = this.visits.get(key);
    if (row === undefined || this.shown.has(row.itemId!)) return;
    this.shown.add(row.itemId!);
    const stage = {
      ...entry(row, sequence, "stage", "system", row.visit!.stage, null),
      workflowVisit: row.visit!,
      fromYou: 0,
      findingCount: 0,
    };
    this.stages.set(key, stage);
    opened.push(stage);
  }

  /** Marks each entry with the visit its turn belongs to, and counts on each stage's row what the user said and pinned there. */
  stamp(entries: readonly AgentTranscriptEntry[], messages: readonly AgentPaneUpdate[]): void {
    if (this.turnVisits.size === 0) return;
    for (const item of entries) {
      const visit = item.turnKey === undefined ? undefined : this.turnVisits.get(item.turnKey);
      if (visit === undefined || item.kind === "stage" || item.kind === "run") continue;
      item.visit = visit;
      const stage = this.stages.get(visit);
      if (stage !== undefined && item.kind === "findings")
        stage.findingCount! += item.findingRows?.length ?? 0;
    }
    for (const message of messages) {
      const turnKey = paneTurnIdentity(message);
      const stage =
        turnKey === null ? undefined : this.stages.get(this.turnVisits.get(turnKey) ?? "");
      if (stage !== undefined && isUserWords(message)) stage.fromYou! += 1;
    }
  }
}

function isUserWords(message: AgentPaneUpdate): boolean {
  return (
    (message.type === "user-message" ||
      message.type === "user-command" ||
      message.type === "user-steer") &&
    !message.origin
  );
}
