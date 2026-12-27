import type { AgentPaneUpdate } from "../bridge";
import { entry } from "./AgentPaneEntry";
import { paneTurnIdentity } from "./AgentPaneIdentity";
import type { AgentTranscriptEntry } from "./AgentPaneTranscriptTypes";

const runRow = "workflow-run";
const visitRow = "workflow-visit";
const questionRow = "workflow-question";
const runEndRow = "workflow-run-end";

/** Whether `visit` does work itself: a stage or a task. */
export const leaf = (visit: { kind: string }): boolean =>
  visit.kind === "work" || visit.kind === "task";

/** Whether `row` is never in a workflow stage: the rail's own rows. */
export const isUnowned = (row: AgentTranscriptEntry): boolean =>
  row.kind === "stage" || row.kind === "run";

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
 * One conversation's workflow rail as the transcript walks it in journal order: the run's title and each stage's row
 * where it is first reached, and the span every row falls in. A stage in this conversation owns every row from its own
 * turn to the next stage's or the run's end; a boundary inside a turn waits for the turn's end, so a turn is only split
 * where it goes on to ask a question, which is the asked visit's from there as it is when it has a turn of its own.
 * Rows are owned by where they fall, not by what they are, so a new kind of row folds with its stage by construction.
 */
export class AgentWorkflowExtents {
  private readonly runs = new Map<string, AgentPaneUpdate>();
  private readonly visits = new Map<string, AgentPaneUpdate>();
  private readonly shown = new Set<string>();
  private readonly stages = new Map<string, AgentTranscriptEntry>();
  /** The visit (`run/visit`) whose span the walk is in, or null outside every stage. */
  span: string | null = null;
  // Rows reached during a turn, shown once it completes so they never split its prompt from its reply.
  private waiting: AgentPaneUpdate[] = [];
  private endsWithTurn = false;
  private asks = false;
  private inTurn = false;
  // A BTW card asked outside every span of a running run is in the stage reached last when that stage has not spoken
  // here, as one working in its own conversation never does; else in the next stage to start.
  private between: AgentTranscriptEntry[] = [];
  private upcoming: string | null = null;
  private running = false;

  // The run prompt's images, which a run's turn carries but its prompt row shows.
  private readonly images = new Map<string, AgentPaneUpdate[]>();
  private readonly claimed = new Set<AgentPaneUpdate>();

  constructor(messages: readonly AgentPaneUpdate[]) {
    const runTurns = new Map<string, string>();
    for (const message of messages) {
      if (message.type === runRow && message.run) this.runs.set(message.run.id, message);
      if (message.type === visitRow && message.visit)
        this.visits.set(visitKey(message.visit.run, message.visit.id), message);
      const turnKey = paneTurnIdentity(message);
      if (turnKey !== null && isWorkflowPrompt(message) && message.origin?.kind === "workflow")
        runTurns.set(turnKey, message.origin.run);
    }
    for (const message of messages) {
      const run =
        message.type === "user-image" ? runTurns.get(paneTurnIdentity(message) ?? "") : undefined;
      if (run === undefined || (this.runs.get(run)?.run?.images.length ?? 0) === 0) continue;
      this.images.set(run, [...(this.images.get(run) ?? []), message]);
      this.claimed.add(message);
    }
  }

  /** Whether `message` is drawn on its run's prompt row, not where it arrived. */
  claims(message: AgentPaneUpdate): boolean {
    return this.claimed.has(message);
  }

  /** The rows `message` reaches before its own: its run's title, then its stage's; and the span it opens or ends. */
  enter(message: AgentPaneUpdate, sequence: number): AgentTranscriptEntry[] {
    const opened: AgentTranscriptEntry[] = [];
    const origin = message.origin?.kind === "workflow" ? message.origin : null;
    if (message.type === questionRow) this.reachWaiting(sequence, opened);
    if (origin !== null && (message.type === questionRow || isWorkflowPrompt(message))) {
      this.title(origin.run, sequence, opened);
      const key = origin.visit > 0 ? visitKey(origin.run, origin.visit) : null;
      if (origin.purpose === "stage" && key !== null) this.stage(key, sequence, opened);
      // A step that asks about itself asks in the box it worked in.
      if (message.type === questionRow) this.asks ||= this.inTurn && key !== this.span;
      this.span = origin.purpose === "summary" || origin.purpose === "notice" ? null : key;
      if (this.span === this.upcoming) this.upcoming = null;
      // A question asked here about a stage that works elsewhere owns only its own turn here.
      const asked = key === null ? null : (this.visits.get(key)?.visit ?? null);
      this.endsWithTurn =
        origin.purpose === "question" && asked !== null && asked.ownConversation && leaf(asked);
    } else if (
      (message.type === runRow && message.run) ||
      (message.type === visitRow && message.visit)
    ) {
      if (this.inTurn) this.waiting.push(message);
      else this.reach(message, sequence, opened);
    }
    // Another stage reached here, before or without its own turn in this conversation, or the run's end, ends the span.
    const visit = message.type === visitRow ? message.visit : undefined;
    if (
      (visit && leaf(visit) && visitKey(visit.run, visit.id) !== this.span) ||
      (message.type === runEndRow && this.span?.startsWith(`${message.run?.id}/`))
    ) {
      if (this.inTurn) this.endsWithTurn = true;
      else this.span = null;
    }
    if (message.type === runEndRow) {
      this.running = false;
      this.between = [];
      this.upcoming = null;
    }
    if (
      message.type === "turn-started" ||
      message.type === "user-message" ||
      message.type === "user-command"
    )
      this.inTurn = true;
    return opened;
  }

  /** The rows `message` reaches after its own: at a turn's end, the boundary and the rows it held back. */
  after(message: AgentPaneUpdate, sequence: number): AgentTranscriptEntry[] {
    if (message.type !== "turn-completed") return [];
    this.inTurn = false;
    if (this.endsWithTurn) this.span = null;
    this.endsWithTurn = false;
    this.asks = false;
    const opened: AgentTranscriptEntry[] = [];
    this.reachWaiting(sequence, opened);
    return opened;
  }

  /** Puts `row` in the span the walk is in, unless it is never in a stage; a BTW card outside every span waits for the next stage. */
  own(row: AgentTranscriptEntry): void {
    if (isUnowned(row)) return;
    if (this.span !== null) {
      row.visit = this.span;
      if (this.asks) row.asked = true;
    } else if (row.kind !== "aside" || !this.running) return;
    else if (this.upcoming !== null) row.visit = this.upcoming;
    else this.between.push(row);
  }

  /** Counts `message` on the row of the stage whose span it falls in when it is the user's own words. */
  heard(message: AgentPaneUpdate): void {
    const stage = this.span === null ? undefined : this.stages.get(this.span);
    if (stage !== undefined && isUserWords(message)) stage.fromYou! += 1;
  }

  /** Counts on each stage's row the findings pinned in its span. */
  finish(entries: readonly AgentTranscriptEntry[]): void {
    for (const item of entries) {
      const stage = item.visit === undefined ? undefined : this.stages.get(item.visit);
      if (stage !== undefined && item.kind === "findings")
        stage.findingCount! += item.findingRows?.length ?? 0;
    }
  }

  private reachWaiting(sequence: number, opened: AgentTranscriptEntry[]): void {
    for (const row of this.waiting) this.reach(row, sequence, opened);
    this.waiting = [];
  }

  private reach(row: AgentPaneUpdate, sequence: number, opened: AgentTranscriptEntry[]): void {
    this.title(row.run?.id ?? row.visit!.run, sequence, opened);
    if (row.visit) this.stage(visitKey(row.visit.run, row.visit.id), sequence, opened);
  }

  private title(run: string, sequence: number, opened: AgentTranscriptEntry[]): void {
    const row = this.runs.get(run);
    if (row === undefined || this.shown.has(row.itemId!)) return;
    this.shown.add(row.itemId!);
    this.running = true;
    // The prompt a run's session was created with exists only inside a stage's turn, which is never shown.
    if (row.run!.prompt.length > 0)
      opened.push({
        ...entry(row, sequence, "message", "user", "You", null),
        id: `${row.itemId}:prompt`,
        text: row.run!.prompt,
      });
    for (const image of this.images.get(run) ?? [])
      opened.push({
        ...entry(image, sequence, "message", "user", "Image", null),
        turnKey: undefined,
      });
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
    if (!leaf(row.visit!)) return;
    for (const aside of this.between) aside.visit = key;
    this.between = [];
    if (this.span !== key) this.upcoming = key;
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
