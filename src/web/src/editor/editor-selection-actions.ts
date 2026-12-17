import { conversationSelections, sendAgentSelection } from "../agent/composer-store";
import { createSelectionActions, type SelectionSend } from "../agent/selection-actions";
import type { ClientSession } from "../bridge";
import { sessionInfo } from "../chrome/session-store";
import { currentEditorOptions } from "../editor-options";
import { editorContexts } from "./editor-context";
import { addInlineReply, type FileAnchor } from "./inline-replies/inline-replies-store";
import { monaco } from "./monaco-setup";
import { anchorPath, rangePlace, selectionExcerpt, selectionQuote } from "./selection-excerpt";
import { editorSelectionPoint, watchSelectionGestures } from "./selection-gestures";

/** Positions actions only on completed gestures; typing and scroll frames never measure layout. */
export function connectSelectionActions(
  session: ClientSession,
  editor: monaco.editor.IStandaloneCodeEditor,
  model: monaco.editor.ITextModel,
) {
  const available = () => sessionInfo(session)?.agentSurface === "structured";
  const target = conversationSelections(session, undefined);
  const actions = createSelectionActions(
    target,
    () => null,
    () => {},
  );
  const deliver = (selection: monaco.IRange): SelectionSend => {
    const quoted = selectionQuote(model, selection);
    const version = model.getVersionId();
    return (excerpt, comment) => {
      if (quoted === null || !currentEditorOptions().inlineReplies) {
        target.sendSelection(excerpt, comment);
        return;
      }
      const sent = sendAgentSelection(session, excerpt, comment, {
        path: anchorPath(model),
        conversationId: null,
        blockId: null,
        place: rangePlace(quoted.range),
        quote: quoted.quote,
      });
      if (sent?.anchor == null) return;
      const liveRange = model.getVersionId() === version ? quoted.range : null;
      addInlineReply(session, model, liveRange, sent.anchor as FileAnchor, comment);
      if (liveRange === null) return;
      // The reply opens below the selection, so one low in the view moves up to leave it room.
      const lastLine = quoted.range.endLineNumber;
      const { height } = editor.getLayoutInfo();
      if (editor.getTopForLineNumber(lastLine) - editor.getScrollTop() > height / 2)
        editor.revealLineInCenter(lastLine, monaco.editor.ScrollType.Smooth);
    };
  };
  const unwatch = watchSelectionGestures(editor, actions, (selection, point) => {
    if (available() && editorContexts.get(session)?.editor === editor)
      actions.show(selectionExcerpt(model, selection), point, deliver(selection));
  });
  return {
    available,
    ask(line: number): boolean {
      const point = editorSelectionPoint(editor, { lineNumber: line, column: 1 });
      if (!available() || point === null) return false;
      const range = new monaco.Range(line, 1, line, model.getLineMaxColumn(line));
      editor.focus();
      return actions.comment(
        { kind: "question", name: `Ask agent about line ${line}` },
        selectionExcerpt(model, range),
        point,
        deliver(range),
      );
    },
    dispose() {
      unwatch();
      actions.dispose();
    },
  };
}
