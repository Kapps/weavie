import type { AgentPaneUpdate } from "../bridge";
import { AgentActivitySegments } from "./AgentActivitySegments";
import { isAgentActivity } from "./AgentPaneActivitySummary";
import { AgentPaneBlocks } from "./AgentPaneBlocks";
import { isAgentPaneDelta } from "./AgentPaneDelta";
import { entry } from "./AgentPaneEntry";
import { paneItemIdentity, paneTurnIdentity } from "./AgentPaneIdentity";
import {
  displayStatus,
  normalizeStatus,
  normalizeText,
  type RequestResolution,
  requestResolutions,
} from "./AgentPaneMessageFormat";
import type { AgentActivityStep, AgentTranscriptEntry } from "./AgentPaneTranscriptTypes";
import { AgentWorkflowExtents, isWorkflowPrompt } from "./AgentWorkflowExtents";
import { planIdentity } from "./agent-plan";
import { isStructuredInput } from "./input-questions";
import { originHeading } from "./turn-origin";

export interface AgentTranscriptProjection {
  segments: AgentActivitySegments;
  entries: AgentTranscriptEntry[];
}

export function projectAgentTranscript(
  messages: readonly AgentPaneUpdate[],
  cards: ReadonlyMap<AgentPaneUpdate, AgentTranscriptEntry>,
  /** Whether a thought or agent message ends a group of work, so an opened work line reads in order. */
  workInOrder: boolean,
): AgentTranscriptProjection {
  const resolved = requestResolutions(messages);
  // A reply card's last state; its row may come before its prompt's, which can wait in the queue.
  const replyCards = new Map<string, string>();
  for (const message of messages)
    if (message.type === "reply-card" && message.itemId)
      replyCards.set(message.itemId, message.status ?? "");
  const reportedTurnErrors = new Set<string>();
  for (const message of messages) {
    if (message.type === "error") {
      const key = paneTurnIdentity(message);
      if (key !== null) {
        reportedTurnErrors.add(key);
      }
    }
  }
  const entries: AgentTranscriptEntry[] = [];
  const segments = new AgentActivitySegments();
  const pendingQuestions = new Set<string>();
  const knownTurns = new Set<string>();
  const blocks = new AgentPaneBlocks();
  const rail = new AgentWorkflowExtents(messages);
  let activeTurn: string | undefined;
  let previousWasUserInput = false;
  let inSteer = false;
  let afterAnswer: string | undefined;
  let sequence = 0;
  let previousThreadId: string | null | undefined;
  let previousTurnId: string | null | undefined;
  let previousTurnKey: string | null = null;
  let hasPreviousTurn = false;

  let span: string | null = null;
  const walk = (source: AgentPaneUpdate): void => {
    const message = isAgentPaneDelta(source)
      ? {
          ...source,
          status: "inProgress",
          type: source.type === "agent-message-delta" ? "item-completed" : "item-started",
        }
      : source;
    // The run's own rows are reached before the message, outside every span.
    const reached = rail.enter(message, sequence);
    if (reached.length > 0) {
      segments.boundary();
      entries.push(...reached);
      sequence += 1;
    }
    // Work in a new span is a group of its own, so a group never holds two stages' work.
    if (rail.span !== span) segments.boundary();
    span = rail.span;
    rail.heard(message);
    if (message.type === "reply-card" || rail.claims(message)) return;
    const card = cards.get(message);
    if (card?.kind === "subagent") return;
    if (card !== undefined) {
      rail.own(card);
      entries.push(card);
      sequence += 1;
      return;
    }
    const turnKey: string | null =
      hasPreviousTurn && message.threadId === previousThreadId && message.turnId === previousTurnId
        ? previousTurnKey
        : paneTurnIdentity(message);
    previousThreadId = message.threadId;
    previousTurnId = message.turnId;
    previousTurnKey = turnKey;
    hasPreviousTurn = true;
    const startsUnknownTurn = turnKey === null || !knownTurns.has(turnKey);
    const startsTurn =
      ((message.type === "user-message" || message.type === "user-command") && startsUnknownTurn) ||
      ((message.type === "user-image" || message.type === "user-selection") &&
        !previousWasUserInput &&
        startsUnknownTurn);
    // A steer is its text row and the attachments after it, or attachments alone once the turn has replied.
    inSteer =
      isUserInput(message) &&
      (message.type === "user-steer" ||
        (previousWasUserInput
          ? inSteer
          : !startsTurn && !startsUnknownTurn && isAttachment(message)));
    previousWasUserInput = isUserInput(message);
    if (turnKey !== null && message.type !== "turn-started") {
      knownTurns.add(turnKey);
    }

    if (
      isUserInput(message) ||
      message.type === "turn-completed" ||
      message.type === "turn-started"
    )
      afterAnswer = undefined;
    if (isStructuredInput(message)) {
      const key = paneItemIdentity(message);
      if (key !== null) pendingQuestions.add(key);
    } else if (message.type === "input-resolved") {
      const key = paneItemIdentity(message);
      if (key !== null && pendingQuestions.delete(key) && message.status === "accepted") {
        blocks.boundary();
        segments.boundary();
        afterAnswer = key;
      }
    } else if (
      (message.type === "user-message" || message.type === "user-command") &&
      message.origin?.kind !== "session"
    )
      blocks.boundary();
    else if (message.type === "user-steer") blocks.steer();
    // A run's own turn is its stage's row, never a prompt; its work still starts a group of its own.
    if (isWorkflowPrompt(message)) {
      segments.boundary();
      activeTurn = message.turnId ?? `turn-${sequence}`;
      return;
    }
    const shown = blocks.take(message, sequence);
    if (shown !== null) {
      for (const row of shown) rail.own(row);
      entries.push(...shown);
      sequence += 1;
      return;
    }

    // Work after the user speaks or the turn ends is a group of its own.
    if (isUserInput(message) || message.type === "turn-completed") segments.boundary();
    if (message.type === "turn-started" && message.turnId) activeTurn = message.turnId;
    const durable = durableEntry(message, resolved, reportedTurnErrors, sequence);
    if (durable !== null) {
      rail.own(durable);
      if (workInOrder && (durable.kind === "thought" || durable.tone === "assistant"))
        segments.boundary();
      if (startsTurn) {
        durable.turnStart = true;
      }
      if (inSteer) durable.steer = true;
      if (afterAnswer && (message.itemType === "agentMessage" || durable.kind === "notice"))
        durable.afterAnswer = afterAnswer;
      const state =
        durable.submissionId === undefined ? undefined : replyCards.get(durable.submissionId);
      if (
        durable.anchor?.card === durable.submissionId &&
        (state === "collapsed" || state === "dismissed")
      )
        durable.replyCard = state;
      if (message.type === "user-message" || message.type === "user-command") {
        activeTurn = message.turnId ?? durable.id;
      }
      // Unscoped requests keep the turn they arrived in when pending rows move to the end.
      durable.turnId ??= activeTurn;
      entries.push(durable);
      sequence += 1;
      return;
    }

    if (!isAgentActivity(message)) {
      return;
    }

    const turn = activeTurn ?? "startup";
    const known = segments.find(message, turn);
    const segment = segments.add(message, turn);
    if (known === undefined) rail.own(segment.entry);
    // A new step puts its group after every entry that preceded the step.
    if (segment.projection.starts(message) && entries.at(-1) !== segment.entry) {
      const at = entries.lastIndexOf(segment.entry);
      if (at >= 0) entries.splice(at, 1);
      entries.push(segment.entry);
    }
    segments.upsert(segment, message);
  };
  for (const source of messages) {
    walk(source);
    const closed = rail.after(source, sequence);
    if (closed.length > 0) {
      segments.boundary();
      entries.push(...closed);
      sequence += 1;
    }
  }
  for (const { entry, projection } of segments.groups.values()) {
    Object.assign(entry, projection.summary(), { detailCount: projection.count });
  }

  const projected = collapseEditLocations(entries);
  rail.finish(projected);
  return { segments, entries: projected };
}

function durableEntry(
  message: AgentPaneUpdate,
  resolved: ReadonlyMap<string, RequestResolution>,
  reportedTurnErrors: ReadonlySet<string>,
  sequence: number,
): AgentTranscriptEntry | null {
  if (message.itemType === "thought") {
    if (normalizeText(message.text) === null) return null;
    return {
      ...entry(message, sequence, "thought", "system", "Thinking", null),
      summary: null,
    };
  }
  const status = displayStatus(message, resolved);
  const tone = status === "pending" ? "pending" : "system";
  if (message.itemType === "backgroundTask") {
    return {
      ...entry(message, sequence, "workflow", "assistant", "Workflow", message.status ?? null),
      actionMessage: message,
    };
  }
  switch (message.type) {
    case "approval-requested":
      return message.itemType === "plan-review"
        ? {
            ...entry(message, sequence, "request", tone, "Plan", status),
            summary: status === "pending" ? "Ready to review in the editor" : null,
          }
        : entry(message, sequence, "request", tone, "Permission", status);
    case "authentication-requested":
      return entry(message, sequence, "request", "pending", "Sign in", status);
    case "edit-location":
      return entry(message, sequence, "notice", "system", "Edit", status);
    case "error":
      return entry(message, sequence, "notice", "error", "Error", status);
    case "goal":
      return entry(message, sequence, "notice", "system", "Goal", status);
    case "input-requested": {
      // The card renders the request as answered, so questions and answers travel as one object.
      const key = paneItemIdentity(message);
      const answers = key === null ? null : (resolved.get(key)?.answers ?? null);
      const request = answers === null ? message : { ...message, answers };
      const label = message.itemType === "url" ? "Link" : "Question";
      return entry(request, sequence, "request", "pending", label, status);
    }
    case "interrupted":
      return entry(message, sequence, "notice", "warning", "Interrupted", status);
    case "agent-message-delta":
    case "item-completed":
      if (message.itemType === "agentMessage") {
        const reply = entry(message, sequence, "message", "assistant", "Agent", null);
        return message.final === true ? { ...reply, final: true } : reply;
      }
      return message.itemType === "plan"
        ? planEntry(
            message,
            sequence,
            resolved.get(paneItemIdentity(message) ?? "")?.status ?? null,
          )
        : null;
    case "turn-completed": {
      const turnKey = paneTurnIdentity(message);
      return normalizeStatus(message.status) === "failed" &&
        (turnKey === null || !reportedTurnErrors.has(turnKey)) &&
        (normalizeText(message.summary) !== null || normalizeText(message.text) !== null)
        ? entry(message, sequence, "notice", "error", "Error", "failed")
        : null;
    }
    case "user-image":
      return entry(message, sequence, "message", "user", "Image", status);
    case "user-selection":
      // The label is the row; the selected values open beneath it.
      return {
        ...entry(message, sequence, "message", "user", "Selection", null),
        actionMessage: message,
        text: null,
      };
    case "user-message":
      return promptEntry(message, submitted(message, promptLabel(message, "You"), sequence));
    case "user-command":
      return promptEntry(message, submitted(message, "Command", sequence));
    case "user-steer":
      return submitted(message, promptLabel(message, "Steer"), sequence);
    case "warning":
      return entry(message, sequence, "notice", "warning", "Warning", status);
    case "notice":
      return entry(message, sequence, "notice", "system", "Notice", status);
    default:
      return null;
  }
}

// An approved plan review's item becomes the agent's plan, which carries the review's outcome.
function planEntry(
  message: AgentPaneUpdate,
  sequence: number,
  outcome: string | null,
): AgentTranscriptEntry {
  const identity = planIdentity(message);
  return {
    actionMessage: identity === null ? null : message,
    detailCount: 0,
    details: [],
    id: paneItemIdentity(message) ?? `plan-${sequence}`,
    turnId: message.turnId ?? undefined,
    turnKey: paneTurnIdentity(message) ?? undefined,
    kind: "plan",
    label: "Plan",
    status: outcome,
    streaming: false,
    summary:
      identity === null
        ? "Plan is unavailable"
        : outcome === null
          ? "Ready to review in the editor"
          : null,
    text: null,
    tone: "assistant",
  };
}

// The row holding a submission's text names it, so the reply to that submission can be found.
function submitted(
  message: AgentPaneUpdate,
  label: string,
  sequence: number,
): AgentTranscriptEntry {
  const typed = entry(message, sequence, "message", "user", label, null);
  const prompt: AgentTranscriptEntry = message.origin ? { ...typed, fromPeer: true } : typed;
  if (!message.itemId) return prompt;
  return message.anchor
    ? { ...prompt, submissionId: message.itemId, anchor: message.anchor }
    : { ...prompt, submissionId: message.itemId };
}

// A primary prompt carries its turn so the pane can rewind to just before it.
function promptEntry(message: AgentPaneUpdate, prompt: AgentTranscriptEntry): AgentTranscriptEntry {
  return message.conversationId || !message.turnId
    ? prompt
    : { ...prompt, promptTurnId: message.turnId };
}

function promptLabel(message: AgentPaneUpdate, label: string): string {
  return originHeading(message.origin) ?? label;
}

function collapseEditLocations(entries: AgentTranscriptEntry[]): AgentTranscriptEntry[] {
  const output: AgentTranscriptEntry[] = [];
  let edits: AgentTranscriptEntry[] = [];
  for (const entry of entries) {
    // A run of edits groups only within one workflow stage's span, so the group keeps that stage.
    if (isEditLocation(entry) && (edits.length === 0 || edits[0]!.visit === entry.visit)) {
      edits.push(entry);
      continue;
    }
    if (isEditLocation(entry)) {
      flushEdits(output, edits);
      edits = [entry];
      continue;
    }

    flushEdits(output, edits);
    edits = [];
    output.push(entry);
  }

  flushEdits(output, edits);
  return output;
}

function flushEdits(output: AgentTranscriptEntry[], edits: AgentTranscriptEntry[]): void {
  if (edits.length === 0) {
    return;
  }

  if (edits.length === 1) {
    output.push(edits[0]!);
    return;
  }

  output.push({
    actionMessage: null,
    detailCount: edits.length,
    details: edits.map((entry) => editStep(entry)),
    id: `edits-${edits[0]?.id ?? "empty"}`,
    turnId: edits[0]?.turnId,
    turnKey: edits[0]?.turnKey,
    ...(edits[0]!.visit === undefined ? {} : { visit: edits[0]!.visit }),
    ...(edits[0]!.asked ? { asked: true } : {}),
    kind: "activity",
    label: "Edits",
    status: null,
    streaming: false,
    summary: `edited ${edits.length} files`,
    text: null,
    tone: "activity",
  });
}

function editStep(entry: AgentTranscriptEntry): AgentActivityStep {
  const step: AgentActivityStep = {
    category: "edit",
    detailText: null,
    id: `${entry.id}:edit`,
    label: entry.text ?? entry.summary ?? "edit",
    status: null,
    tone: "muted",
  };
  return entry.actionMessage === null ? step : { ...step, actionMessage: entry.actionMessage };
}

function isUserInput(message: AgentPaneUpdate): boolean {
  return (
    message.type === "user-message" ||
    message.type === "user-command" ||
    message.type === "user-steer" ||
    message.type === "user-image" ||
    message.type === "user-selection"
  );
}

function isAttachment(message: AgentPaneUpdate): boolean {
  return message.type === "user-image" || message.type === "user-selection";
}

function isEditLocation(entry: AgentTranscriptEntry): boolean {
  return entry.actionMessage?.type === "edit-location";
}
