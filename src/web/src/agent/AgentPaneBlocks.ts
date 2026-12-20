import type { AgentPaneUpdate } from "../bridge";
import type { AgentCardRef } from "../editor/tab-entry";
import { entry, inConversation } from "./AgentPaneEntry";
import { blockKey } from "./AgentPaneIdentity";
import { normalizeText } from "./AgentPaneMessageFormat";
import type {
  AgentBlockTranscriptEntry,
  AgentTranscriptEntry,
  AgentTranscriptSnapshot,
} from "./AgentPaneTranscriptTypes";
import { dashboardIdOf } from "./card-presses";

const dashboardPrefix = "dashboard:";
const labels = { chart: "Chart", table: "Table", finding: "Finding", walkthrough: "Walkthrough" };

/** Whether `entry` is a card a user can open and collapse. */
export const isCard = (entry: AgentTranscriptEntry): boolean =>
  entry.kind === "aside" || entry.kind === "dashboard" || entry.kind === "walkthrough";

/** The reader published by this request, scoped to its own conversation. */
export const requestedWalkthrough = (
  entry: AgentTranscriptEntry,
): AgentTranscriptEntry | undefined =>
  entry.walkthroughRequest
    ? entry.asideEntries?.find((row) => row.kind === "walkthrough")
    : undefined;

/** The card `entry` is, for opening its tab; null for an entry that is not one. */
export function cardOf(entry: AgentTranscriptEntry): AgentCardRef | null {
  const conversationId = entry.conversationId ?? null;
  if (entry.kind === "dashboard")
    return { kind: "dashboard", conversationId, dashboardId: entry.dashboardId! };
  if (entry.block !== undefined)
    return {
      kind: entry.kind === "walkthrough" ? "walkthrough" : "block",
      conversationId,
      blockId: entry.block.id,
    };
  if ((entry.kind === "aside" || entry.kind === "subagent") && conversationId !== null)
    return { kind: entry.kind, conversationId };
  return null;
}

/** The transcript entry id of dashboard `dashboardId` in one conversation. */
export const dashboardEntryId = (conversationId: string | null, dashboardId: string): string =>
  `dashboard-${dashboardId}@${conversationId ?? ""}`;

const durable = new Set(["block", "dashboard", "findingUpdate"]);

/** Whether `message` is a row this projection draws as an entry of its own, never a step of the work around it. */
export const isDurableRow = (message: AgentPaneUpdate): boolean =>
  durable.has(message.itemType ?? "");

/** The last row of the user's prompt or steer, including its attachments. */
export const latestFindingPrompt = (entries: readonly AgentTranscriptEntry[]): number =>
  entries.findLastIndex((entry) => entry.tone === "user" && !entry.fromPeer);

/** The finding and correction rows of `entries`' findings cards, in order. */
export const findingRowsOf = (entries: readonly AgentTranscriptEntry[]): AgentTranscriptEntry[] =>
  entries.flatMap((entry) => entry.findingRows ?? []);

const updatedByTranscript = new WeakMap<AgentTranscriptSnapshot, ReadonlySet<string>>();

/** The ids of the findings pinned again since the user last spoke in `transcript`: the cards they have yet to read. */
export function findingsUpdatedSincePrompt(
  transcript: AgentTranscriptSnapshot,
): ReadonlySet<string> {
  let updated = updatedByTranscript.get(transcript);
  if (updated === undefined) {
    const entries = transcript.entries;
    const prompt = latestFindingPrompt(entries);
    const since = entries.slice(prompt + 1);
    updated = new Set([
      ...findingRowsOf(since)
        .filter((entry) => entry.kind === "finding-updated")
        .map((entry) => entry.findingUpdate!.id),
      ...since.flatMap((entry) => entry.findingRepins ?? []),
    ]);
    updatedByTranscript.set(transcript, updated);
  }
  return updated;
}

type Card = AgentTranscriptEntry & { asideEntries: AgentTranscriptEntry[] };
type Findings = AgentTranscriptEntry & {
  findingRows: AgentTranscriptEntry[];
  findingRepins: string[];
};

/**
 * Projects a conversation's block rows: a loose block is its own entry; a dashboard's row is its card, which holds
 * every block row that names it, wherever that row sits. A block added in a later turn also leaves a line there.
 * An exchange’s findings are one card at the place of its first, holding each finding and each correction of a finding
 * from an earlier exchange. Re-pinning a member updates it in place.
 */
export class AgentPaneBlocks {
  private readonly cards = new Map<string, Card>();
  private readonly waiting = new Map<string, AgentTranscriptEntry[]>();
  // The cards a row collapses: dashboards by item id, walkthroughs by block id, which can't hold the item id's ':'.
  private readonly collapsible = new Map<string, AgentTranscriptEntry>();
  private findings: Findings | null = null;
  private steered = false;

  /** A prompt or an answered question starts a new findings card with the next pin. */
  boundary(): void {
    this.findings = null;
    this.steered = false;
  }

  /** The user's steer: the next finding pinned is marked as the first after it. */
  steer(): void {
    this.steered = true;
  }

  /** The entries `message` adds at its place, or null when it is not a block or dashboard row. */
  take(message: AgentPaneUpdate, sequence: number): AgentTranscriptEntry[] | null {
    const collapsed =
      message.type === "dashboard-collapsed"
        ? message.itemId
        : message.type === "block-collapsed"
          ? message.blockId
          : undefined;
    if (collapsed) {
      const card = this.collapsible.get(collapsed);
      if (card !== undefined) card.asideCollapsed = message.status === "collapsed";
      return [];
    }
    if (message.itemType === "dashboard" && message.itemId) {
      if (message.type !== "item-completed") return [];
      const card = dashboardCard(message, sequence, this.waiting.get(message.itemId) ?? []);
      this.waiting.delete(message.itemId);
      this.cards.set(message.itemId, card);
      this.collapsible.set(message.itemId, card);
      return [card];
    }
    if (message.type !== "item-completed" || !message.blockId) return null;
    if (message.itemType === "findingUpdate") {
      const ref = blockReference(message);
      const row: AgentTranscriptEntry = {
        ...entry(message, sequence, "finding-updated", "assistant", "Finding updated", null),
        ...inConversation(message),
        findingUpdate: ref,
      };
      const rows = this.findings?.findingRows;
      const at =
        rows?.findIndex((member) => (member.findingUpdate ?? member.block)?.id === ref.id) ?? -1;
      if (at < 0) return this.finding(message, sequence, row);
      // Pinned again in its own card: the finding changes in place, and a correction shows the latest change.
      this.findings!.findingRepins.push(ref.id);
      const kept = rows![at]!;
      if (kept.findingUpdate)
        rows![at] = { ...row, id: kept.id, ...(kept.afterSteer ? { afterSteer: true } : {}) };
      return [];
    }
    if (message.itemType !== "block") return null;
    if (message.category === "finding")
      return this.finding(message, sequence, blockEntry(message, sequence, null));
    if (message.category === "walkthrough") {
      const card = blockEntry(message, sequence, null);
      this.collapsible.set(message.blockId, card);
      return [card];
    }
    const parent = message.parentItemId?.startsWith(dashboardPrefix) ? message.parentItemId : null;
    const block = blockEntry(message, sequence, parent === null ? null : dashboardIdOf(parent));
    if (parent === null) return [block];
    const card = this.cards.get(parent);
    if (card !== undefined) card.asideEntries.push(block);
    else this.waiting.set(parent, [...(this.waiting.get(parent) ?? []), block]);
    const line = normalizeText(message.text);
    return line === null ? [] : [addedEntry(message, sequence, block, line)];
  }

  private finding(
    message: AgentPaneUpdate,
    sequence: number,
    row: AgentTranscriptEntry,
  ): AgentTranscriptEntry[] {
    const member: AgentTranscriptEntry = this.steered ? { ...row, afterSteer: true } : row;
    this.steered = false;
    if (this.findings !== null) {
      this.findings.findingRows.push(member);
      return [];
    }
    this.findings = {
      ...entry(message, sequence, "findings", "assistant", "Finding", null),
      ...inConversation(message),
      id: `findings:${row.id}`,
      text: null,
      findingRows: [member],
      findingRepins: [],
    };
    return [this.findings];
  }
}

function blockReference(message: AgentPaneUpdate) {
  const id = message.blockId!;
  return { id, key: blockKey(message.providerId, message.conversationId, id) };
}

function blockEntry(
  message: AgentPaneUpdate,
  sequence: number,
  dashboardId: string | null,
): AgentBlockTranscriptEntry {
  const kind =
    message.category === "table" ||
    message.category === "finding" ||
    message.category === "walkthrough"
      ? message.category
      : "chart";
  return {
    ...entry(
      message,
      sequence,
      kind === "walkthrough" ? kind : "block",
      "assistant",
      labels[kind],
      null,
    ),
    ...inConversation(message),
    ...(dashboardId === null ? {} : { dashboardId }),
    // A member's text is the line its turn shows, never the block's.
    text: null,
    block: { ...blockReference(message), kind },
  };
}

function dashboardCard(
  message: AgentPaneUpdate,
  sequence: number,
  members: AgentTranscriptEntry[],
): Card {
  const dashboardId = dashboardIdOf(message.itemId!);
  return {
    ...entry(message, sequence, "dashboard", "assistant", "Dashboard", null),
    ...inConversation(message),
    id: dashboardEntryId(message.conversationId ?? null, dashboardId),
    asideEntries: members,
    dashboardId,
  };
}

function addedEntry(
  message: AgentPaneUpdate,
  sequence: number,
  block: AgentBlockTranscriptEntry,
  line: string,
): AgentTranscriptEntry {
  return {
    ...entry(message, sequence, "block-added", "assistant", block.label, null),
    ...inConversation(message),
    id: `${block.id}:added`,
    summary: `${block.summary ?? block.label} · ${line}`,
    text: null,
    dashboardId: block.dashboardId!,
  };
}
