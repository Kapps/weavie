import type { ClientSession } from "../bridge";
import { watchDomSelectionGestures } from "../editor/selection-gestures";
import type { AgentSelection } from "./composer-state";
import { createSelectionActions, sendToConversation } from "./selection-actions";

/** Offers explicit actions for a completed selection wholly inside this reply. */
export const installReplySelection = (host: HTMLElement, session: ClientSession): (() => void) =>
  installTextSelection(host, session, (text) => ({ label: selectionLabel(text), text })).dispose;

/**
 * Offers the selection actions for text highlighted inside `host`, attached as `select` words it, and `comment`,
 * which opens the comment box at `anchor` for something picked whole.
 */
export function installTextSelection(
  host: HTMLElement,
  session: ClientSession,
  select: (text: string) => AgentSelection,
): { comment: (selection: AgentSelection, anchor: Element) => void; dispose: () => void } {
  const actions = createSelectionActions(host, session, () => null);
  const under = (rect: DOMRect): { x: number; y: number } => ({ x: rect.left, y: rect.bottom });
  const unwatch = watchDomSelectionGestures(
    host,
    (range, text) =>
      actions.show(select(text), under(range.getBoundingClientRect()), sendToConversation),
    actions.clear,
  );
  return {
    comment: (selection, anchor) =>
      actions.comment(selection, under(anchor.getBoundingClientRect()), sendToConversation),
    dispose: () => {
      unwatch();
      actions.dispose();
    },
  };
}

const LABEL_LENGTH = 60;
/** A one-line chip label for selected text. */
export function selectionLabel(text: string): string {
  const line = text.replace(/\s+/g, " ").trim();
  return line.length <= LABEL_LENGTH ? line : `${line.slice(0, LABEL_LENGTH - 1)}…`;
}
