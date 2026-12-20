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
import { editorSelectionPoint, watchSelectionGestures } from "./selection-gestures";

type EditorSource = Pick<TextEditorConnection, "editor" | "session" | "model">;

/** Captures the quote with the excerpt. Returns whether the answer has a place in the editor. */
export function editorSelectionSender(
  connection: EditorSource,
  range: monaco.IRange,
  source: "code" | "item",
) {
  const version = connection.model.getVersionId();
  const { editor, model, session } = connection;
  // A whole item can sit on a blank line, which has no code to quote.
  const quoted = selectionQuote(model, range) ?? (source === "item" ? { range, quote: "" } : null);
  return (excerpt: AgentSelection, comment: string): boolean => {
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
    const liveRange = model.getVersionId() === version ? quoted.range : null;
    addInlineReply(session, model, liveRange, anchor, comment, source === "item" ? excerpt : null);
    // The reply opens below the selection, so one low in the view moves up to leave it room.
    const lastLine = quoted.range.endLineNumber;
    const { height } = editor.getLayoutInfo();
    if (
      liveRange !== null &&
      editor.getTopForLineNumber(lastLine) - editor.getScrollTop() > height / 2
    )
      editor.revealLineInCenter(lastLine, monaco.editor.ScrollType.Smooth);
    return true;
  };
}

/** Positions actions only on completed gestures; typing and scroll frames never measure layout. */
export function connectSelectionActions(connection: EditorSource) {
  const { editor, model, session } = connection;
  const available = () => sessionInfo(session)?.agentSurface === "structured";
  const actions = createSelectionActions(
    conversationSelections(session, undefined),
    () => null,
    () => {},
  );
  const unwatch = watchSelectionGestures(editor, actions, (selection, point) => {
    if (available() && editorContexts.get(session)?.editor === editor)
      actions.show(
        selectionExcerpt(model, selection),
        point,
        editorSelectionSender(connection, selection, "code"),
      );
  });
  return {
    available,
    ask(line: number): boolean {
      const point = editorSelectionPoint(editor, { lineNumber: line, column: 1 });
      if (!available() || point === null) return false;
      const range = new monaco.Range(line, 1, line, model.getLineMaxColumn(line));
      const excerpt = selectionExcerpt(model, range);
      editor.focus();
      return actions.comment(
        { kind: "question", name: `Ask agent about line ${line}` },
        () => excerpt,
        point,
        editorSelectionSender(connection, range, "code"),
      );
    },
    dispose() {
      unwatch();
      actions.dispose();
    },
  };
}
