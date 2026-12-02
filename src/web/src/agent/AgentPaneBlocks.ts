import type { AgentPaneUpdate } from "../bridge";
import { entry, inConversation } from "./AgentPaneEntry";
import { blockKey } from "./AgentPaneIdentity";
import { normalizeText } from "./AgentPaneMessageFormat";
import type {
  AgentBlockTranscriptEntry,
  AgentTranscriptEntry,
  AgentTranscriptSnapshot,
} from "./AgentPaneTranscriptTypes";
import type { CollapsibleCard } from "./agent-cards";
import { type CardPresses, dashboardIdOf } from "./card-presses";

const dashboardPrefix = "dashboard:";
const labels = { chart: "Chart", table: "Table", finding: "Finding", walkthrough: "Walkthrough" };

/** Whether `entry` is a card a user can open and collapse. */
export const isCard = (entry: AgentTranscriptEntry): boolean =>
  entry.kind === "aside" || entry.kind === "dashboard" || entry.kind === "walkthrough";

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

const updatedByTranscript = new WeakMap<AgentTranscriptSnapshot, ReadonlySet<string>>();

/** The ids of the findings pinned again since the user last spoke in `transcript`: the cards they have yet to read. */
export function findingsUpdatedSincePrompt(
  transcript: AgentTranscriptSnapshot,
): ReadonlySet<string> {
  let updated = updatedByTranscript.get(transcript);
  if (updated === undefined) {
    const entries = transcript.entries;
    const prompt = latestFindingPrompt(entries);
    updated = new Set(
      entries
        .slice(prompt + 1)
        .filter((entry) => entry.kind === "finding-updated")
        .map((entry) => entry.findingUpdate!.id),
    );
    updatedByTranscript.set(transcript, updated);
  }
  return updated;
}

type Card = AgentTranscriptEntry & { asideEntries: AgentTranscriptEntry[] };

/**
 * Projects a conversation's block rows: a loose block is its own entry; a dashboard's row is its card, which holds
 * every block row that names it, wherever that row sits. A block added in a later turn also leaves a line there,
 * and a finding pinned again leaves a row that says what changed.
 */
export class AgentPaneBlocks {
  constructor(private readonly presses: CardPresses) {}

  private readonly cards = new Map<string, Card>();
  private readonly waiting = new Map<string, AgentTranscriptEntry[]>();
  // The cards a row collapses: dashboards by item id, walkthroughs by block id, which can't hold the item id's ':'.
  private readonly collapsible = new Map<string, AgentTranscriptEntry>();

  // A card's collapse reads the user's press while the host has yet to record it, and what the host recorded after.
  private pressable(card: AgentTranscriptEntry, ref: CollapsibleCard): void {
    let recorded = false;
    const presses = this.presses;
    Object.defineProperty(card, "asideCollapsed", {
      enumerable: true,
      get: () => presses.collapsed(ref) ?? recorded,
      set: (value: boolean) => {
        recorded = value;
      },
    });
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
      this.pressable(card, {
        kind: "dashboard",
        conversationId: message.conversationId ?? null,
        dashboardId: card.dashboardId!,
      });
      this.waiting.delete(message.itemId);
      this.cards.set(message.itemId, card);
      this.collapsible.set(message.itemId, card);
      return [card];
    }
    if (message.type !== "item-completed" || !message.blockId) return null;
    if (message.itemType === "findingUpdate") {
      return [
        {
          ...entry(message, sequence, "finding-updated", "assistant", "Finding updated", null),
          ...inConversation(message),
          findingUpdate: blockReference(message),
        },
      ];
    }
    if (message.itemType !== "block") return null;
    if (message.category === "walkthrough") {
      const card = blockEntry(message, sequence, null);
      this.pressable(card, {
        kind: "walkthrough",
        conversationId: message.conversationId ?? null,
        blockId: message.blockId,
      });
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
