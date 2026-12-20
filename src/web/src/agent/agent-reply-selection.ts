import { watchDomSelectionGestures } from "../editor/selection-gestures";
import { holdRow } from "./agent-block-selection";
import type { AgentRow } from "./agent-row-context";
import type { AgentSelection } from "./composer-state";
import type { ConversationSelections } from "./composer-store";
import { createSelectionActions, type SelectionPoint } from "./selection-actions";

/** Words selected text as a reply's excerpt. */
export const replyExcerpt = (text: string): AgentSelection => ({
  label: selectionLabel(text),
  text,
});

/**
 * The selection actions send to `target`; the transcript `row` stays mounted, and
 * `held` hears, while they are open.
 */
export function rowSelectionActions(
  target: ConversationSelections,
  row: AgentRow | undefined,
  held: (open: boolean) => void,
) {
  const actions = createSelectionActions(
    target,
    () => null,
    (open) => {
      held(open);
      if (row !== undefined) holdRow("comment", row.rowId, open);
    },
  );
  return {
    show: (selection: AgentSelection, point: SelectionPoint) =>
      actions.show(selection, point, target.sendSelection),
    comment: (name: string, selection: AgentSelection, point: SelectionPoint) =>
      actions.comment({ name, kind: "comment" }, () => selection, point, target.sendSelection),
    clear: actions.clear,
    dispose: actions.dispose,
  };
}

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
  const actions = rowSelectionActions(target, row, () => {});
  const under = (rect: DOMRect, source: Node): SelectionPoint => ({
    x: rect.left,
    y: rect.bottom,
    source,
  });
  const unwatch = watchDomSelectionGestures(
    host,
    (range, text) =>
      void actions.show(select(text), under(range.getBoundingClientRect(), range.endContainer)),
    actions.clear,
  );
  return {
    comment: (name, selection, anchor) =>
      actions.comment(name, selection, under(anchor.getBoundingClientRect(), anchor)),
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
