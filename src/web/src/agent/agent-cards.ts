import type { ClientSession } from "../bridge";
import { liveKeyHint } from "../commands/keys-live";
import { runCommandInSessionWithFeedback, runCommandWithFeedback } from "../commands/registry";
import { CommandIds } from "../commands/types";
import type { AgentCardRef } from "../editor/tab-entry";
import { notify } from "../notify/notify";
import type { AgentTranscriptEntry } from "./AgentPaneTranscriptTypes";
import { ownOnFocus } from "./agent-command-owner";
import { agentPaneModel } from "./pane-store";

/** A card with a collapsed state, kept in its conversation's history. */
export type CollapsibleCard = Extract<
  AgentCardRef,
  { kind: "aside" | "dashboard" | "walkthrough" }
>;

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

/** The card a command's `args` name; null when they name none, and throws when they name one badly. */
export function namedCard(args: unknown): AgentCardRef | null {
  if (typeof args !== "object" || args === null) return null;
  const { kind, conversationId = null, dashboardId, blockId } = args as Record<string, unknown>;
  if (
    kind === undefined &&
    conversationId === null &&
    dashboardId === undefined &&
    blockId === undefined
  )
    return null;
  if (conversationId !== null && typeof conversationId !== "string")
    throw new Error("A card's conversationId must be a string, or null for the main conversation.");
  if ((kind === "subagent" || kind === "aside") && conversationId !== null)
    return { kind, conversationId };
  if (kind === "dashboard" && typeof dashboardId === "string")
    return { kind, conversationId, dashboardId };
  if ((kind === "block" || kind === "walkthrough") && typeof blockId === "string")
    return { kind, conversationId, blockId };
  throw new Error(
    "Name a card by kind: subagent or aside with its conversationId, dashboard with its dashboardId, block or walkthrough with its blockId.",
  );
}

/** Stops the turn side conversation `conversationId` is working on, as Stop on its card does. */
export const stopAside = (session: ClientSession, conversationId: string): Promise<unknown> =>
  runCommandInSessionWithFeedback(session, CommandIds.stopAgentAside, { conversationId });

/** Opens `card` in an editor tab of its session. */
export const openCard = (card: AgentCardRef): Promise<unknown> =>
  runCommandWithFeedback(CommandIds.openAgentCard, card);

/** The tooltip of every control that opens a card in a tab. */
export const openCardTitle = (): string =>
  `Open Card in Tab${liveKeyHint(CommandIds.openAgentCard)}`;

/** Collapses or expands `card` on this page at once, and records it in the session's history. */
export function setCardCollapsed(
  session: ClientSession,
  card: CollapsibleCard,
  collapsed: boolean,
): void {
  // Sent first, so a send that throws leaves no press waiting on an echo that never comes.
  const sent = session.feature("agent").request("setCardCollapsed", {
    conversationId: card.conversationId,
    dashboardId: card.kind === "dashboard" ? card.dashboardId : null,
    blockId: card.kind === "walkthrough" ? card.blockId : null,
    collapsed,
  });
  const refused = agentPaneModel(session)!.pressCard(card, collapsed);
  sent.catch((error: unknown) => {
    refused();
    notify("error", error instanceof Error ? error.message : String(error));
  });
}

/** What a card is called where its transcript isn't around it: in the strip and on its tab. */
export function cardName(entry: AgentTranscriptEntry): string {
  if (entry.kind === "subagent") return `Subagent · ${entry.subagent?.name ?? entry.summary}`;
  if (entry.kind === "aside" && entry.summary !== null)
    return `${entry.label} · ${entry.summary.split("\n")[0]}`;
  return entry.summary ?? entry.label;
}

/** What the card commands act on when no card is named: the card the user last pressed or focused. */
export interface OwnedCard {
  session: ClientSession;
  card: AgentCardRef;
  /** Collapses or expands the card; null for one that has no collapsed state, a lone block. */
  toggle: (() => void) | null;
}

export const cardFocusContext = "agentCardFocused";

// A press inside a card inside a card reaches the inner one first, which takes it; the outer one leaves it.
const claimed = new WeakSet<Event>();

/** Makes the card the user presses or focuses the one the card commands act on, until they move on. */
export function ownCardOnFocus(target: () => OwnedCard | null): (event: Event) => void {
  const own = ownOnFocus(cardFocusContext, target);
  return (event) => {
    if (claimed.has(event) || target() === null) return;
    claimed.add(event);
    own(event);
  };
}

/** "updated 14:32": when a block, or a dashboard's newest block, last changed. */
export const blockUpdatedAt = (ms: number): string =>
  `updated ${new Date(ms).toLocaleTimeString([], { hour: "2-digit", minute: "2-digit" })}`;
