import type { Accessor } from "solid-js";
import { createStore, reconcile, type SetStoreFunction } from "solid-js/store";
import type { AgentPaneUpdate, ClientSession } from "../bridge";
import { liveKeyHint } from "../commands/keys-live";
import { runCommandInSessionWithFeedback, runCommandWithFeedback } from "../commands/registry";
import { CommandIds } from "../commands/types";
import { type AgentCardRef, cardTabPath } from "../editor/tab-entry";
import { dashboardIdOf } from "./AgentPaneBlocks";
import type { AgentTranscriptEntry } from "./AgentPaneTranscriptTypes";
import { ownOnFocus } from "./agent-command-owner";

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

// Per session, by card: the collapse the user last pressed, and how many presses the host has yet to record.
interface Press {
  collapsed: boolean;
  unrecorded: number;
}
type Presses = [
  Record<string, Press | undefined>,
  SetStoreFunction<Record<string, Press | undefined>>,
];
const presses = new WeakMap<ClientSession, Presses>();
const pressesOf = (session: ClientSession): Presses => {
  let held = presses.get(session);
  if (held === undefined) {
    held = createStore<Record<string, Press | undefined>>({});
    presses.set(session, held);
  }
  return held;
};

/** Whether `card` is collapsed: the user's last press until the host records every press, then `recorded`. */
export function cardCollapsed(
  session: ClientSession,
  card: CollapsibleCard,
  recorded: Accessor<boolean>,
): Accessor<boolean> {
  const [pressed] = pressesOf(session);
  const key = cardTabPath(card);
  return () => pressed[key]?.collapsed ?? recorded();
}

/** The card a live pane message records a collapse of, if it is one. */
function recordedCard(message: AgentPaneUpdate): CollapsibleCard | null {
  const conversationId = message.conversationId ?? null;
  if (message.type === "side-conversation-collapsed")
    return conversationId === null ? null : { kind: "aside", conversationId };
  if (message.type === "dashboard-collapsed")
    return { kind: "dashboard", conversationId, dashboardId: dashboardIdOf(message.itemId!) };
  if (message.type === "block-collapsed")
    return { kind: "walkthrough", conversationId, blockId: message.blockId! };
  return null;
}

/** Counts a collapse the host recorded against the presses still waiting on it. */
export function noteCardRecorded(session: ClientSession, message: AgentPaneUpdate): void {
  const card = recordedCard(message);
  if (card === null) return;
  const [pressed, setPressed] = pressesOf(session);
  const key = cardTabPath(card);
  const press = pressed[key];
  if (press !== undefined)
    setPressed(
      key,
      press.unrecorded > 1 ? { ...press, unrecorded: press.unrecorded - 1 } : undefined,
    );
}

/** Forgets every press, for a transcript fetched again whole, which holds whatever the host recorded. */
export function forgetCardPresses(session: ClientSession): void {
  pressesOf(session)[1](reconcile({}));
}

/** Collapses or expands `card` on this page at once, and records it in the session's history. */
export function setCardCollapsed(
  session: ClientSession,
  card: CollapsibleCard,
  collapsed: boolean,
): void {
  const [pressed, setPressed] = pressesOf(session);
  const key = cardTabPath(card);
  setPressed(key, { collapsed, unrecorded: (pressed[key]?.unrecorded ?? 0) + 1 });
  session.feature("agent").publish("setCardCollapsed", {
    conversationId: card.conversationId,
    dashboardId: card.kind === "dashboard" ? card.dashboardId : null,
    blockId: card.kind === "walkthrough" ? card.blockId : null,
    collapsed,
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
