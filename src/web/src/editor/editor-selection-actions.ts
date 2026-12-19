import {
  type AgentSelection,
  conversationSelections,
  sendAgentSelection,
} from "../agent/composer-store";
import { createSelectionActions } from "../agent/selection-actions";
import { sessionInfo } from "../chrome/session-store";
import { currentEditorOptions } from "../editor-options";
import { editorContexts, type TextEditorConnection } from "./editor-context";
import { addInlineReply } from "./inline-replies/inline-replies-store";
import { monaco } from "./monaco-setup";
import { anchorPath, rangePlace, selectionExcerpt, selectionQuote } from "./selection-excerpt";
import { watchSelectionGestures } from "./selection-gestures";

/** Sends to this editor's conversation. Returns whether the answer has a place in the editor. */
export function sendEditorSelection(
  connection: TextEditorConnection,
  range: monaco.IRange,
  excerpt: AgentSelection,
  comment: string,
  source: "code" | "item",
): boolean {
  const { editor, model, session } = connection;
  // A whole item can sit on a blank line, which has no code to quote.
  const quoted = selectionQuote(model, range) ?? (source === "item" ? { range, quote: "" } : null);
  if (!currentEditorOptions().inlineReplies || quoted === null) {
    sendAgentSelection(session, excerpt, comment, null);
    return false;
  }
  const anchor = sendAgentSelection(session, excerpt, comment, (card, selectionId) => ({
    card,
    selectionId: source === "item" ? selectionId : null,
    path: anchorPath(model),
    place: rangePlace(quoted.range),
    quote: quoted.quote,
  }));
  if (anchor === null) return false;
  addInlineReply(session, model, quoted.range, anchor, comment, source === "item" ? excerpt : null);
  // The reply opens below the selection, so one low in the view moves up to leave it room.
  const lastLine = quoted.range.endLineNumber;
  const { height } = editor.getLayoutInfo();
  if (editor.getTopForLineNumber(lastLine) - editor.getScrollTop() > height / 2)
    editor.revealLineInCenter(lastLine, monaco.editor.ScrollType.Smooth);
  return true;
}

/** Positions actions only on completed gestures; typing and scroll frames never measure layout. */
export function connectSelectionActions(connection: TextEditorConnection): () => void {
  const { editor, model, session } = connection;
  const actions = createSelectionActions(
    conversationSelections(session, undefined),
    () => null,
    () => {},
  );
  const unwatch = watchSelectionGestures(editor, actions, (selection, point) => {
    if (
      editorContexts.get(session) !== connection ||
      sessionInfo(session)?.agentSurface !== "structured"
    )
      return;
    actions.show(selectionExcerpt(model, selection), point, (excerpt, comment) =>
      sendEditorSelection(connection, selection, excerpt, comment, "code"),
    );
  });
  return () => {
    unwatch();
    actions.dispose();
  };
}
