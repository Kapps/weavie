import { createStore, reconcile } from "solid-js/store";
import type { AgentPaneUpdate } from "../bridge";
import { cardTabPath } from "../editor/tab-entry";
import type { CollapsibleCard } from "./agent-cards";

const dashboardPrefix = "dashboard:";

/** The dashboard id a dashboard row's item id names. */
export const dashboardIdOf = (itemId: string): string => itemId.slice(dashboardPrefix.length);

/** The collapse the user last pressed on each card, until the host has recorded every press. */
export interface CardPresses {
  /** The pressed state of `card` while a press waits on the host, else undefined. */
  collapsed(card: CollapsibleCard): boolean | undefined;
}

/** A session's card presses: every reader of a card's collapse goes through `collapsed`. */
export function createCardPresses() {
  const [pressed, setPressed] = createStore<
    Record<string, { collapsed: boolean; unrecorded: number } | undefined>
  >({});
  return {
    collapsed: (card: CollapsibleCard): boolean | undefined =>
      pressed[cardTabPath(card)]?.collapsed,
    /** Shows `collapsed` at once; the returned function takes the press back when the host refuses it. */
    press(card: CollapsibleCard, collapsed: boolean): () => void {
      const key = cardTabPath(card);
      setPressed(key, { collapsed, unrecorded: (pressed[key]?.unrecorded ?? 0) + 1 });
      return () => setPressed(key, undefined);
    },
    /** Counts a collapse the host recorded against the presses still waiting on it. */
    recorded(message: AgentPaneUpdate): void {
      const card = recordedCard(message);
      if (card === null) return;
      const key = cardTabPath(card);
      const press = pressed[key];
      if (press !== undefined)
        setPressed(
          key,
          press.unrecorded > 1 ? { ...press, unrecorded: press.unrecorded - 1 } : undefined,
        );
    },
    /** Forgets every press, for a transcript read whole, which holds whatever the host recorded. */
    forget(): void {
      setPressed(reconcile({}));
    },
  };
}

/** The card a pane message records a collapse of, if it is one. */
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
