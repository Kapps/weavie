import { watchDomSelectionGestures } from "../editor/selection-gestures";
import { holdRow } from "./agent-block-selection";
import type { AgentRow } from "./agent-row-context";
import type { AgentSelection } from "./composer-state";
import type { ConversationSelections } from "./composer-store";
import { createSelectionActions } from "./selection-actions";

/** Words selected text as a reply's excerpt. */
export const replyExcerpt = (text: string): AgentSelection => ({
  label: selectionLabel(text),
  text,
});

/**
 * Offers the selection actions for text highlighted inside `host`, attached as `select` words it, and `comment`,
 * which opens the comment box named `name` at `anchor` for something picked whole. The transcript `row` drawing
 * `host` stays mounted while either is open.
 */
export function installTextSelection(
  host: HTMLElement,
  target: ConversationSelections,
  select: (text: string) => AgentSelection,
  row: AgentRow | undefined,
): {
  comment: (name: string, selection: AgentSelection, anchor: Element) => boolean;
  dispose: () => void;
} {
  const actions = createSelectionActions(
    host,
    target,
    () => null,
    (open) => row && holdRow("comment", row.rowId, open),
  );
  const under = (rect: DOMRect): { x: number; y: number } => ({ x: rect.left, y: rect.bottom });
  const unwatch = watchDomSelectionGestures(
    host,
    (range, text) =>
      void actions.show(select(text), under(range.getBoundingClientRect()), target.sendSelection),
    actions.clear,
  );
  return {
    comment: (name, selection, anchor) =>
      actions.comment(name, selection, under(anchor.getBoundingClientRect()), target.sendSelection),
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
