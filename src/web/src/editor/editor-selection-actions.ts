import {
  type AgentSelection,
  conversationSelections,
  sendAgentSelection,
} from "../agent/composer-store";
import { createSelectionActions } from "../agent/selection-actions";
import { sessionInfo } from "../chrome/session-store";
import { currentEditorOptions } from "../editor-options";
import { notify } from "../notify/notify";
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
  const { editor, model, session } = connection;
  const version = model.getVersionId();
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

// View zones (including removed code), widgets and the gutter can report a neighbouring line.
function codePosition({ target }: monaco.editor.IEditorMouseEvent): monaco.IPosition | null {
  const { CONTENT_TEXT, CONTENT_EMPTY } = monaco.editor.MouseTargetType;
  return target.type === CONTENT_TEXT ||
    (target.type === CONTENT_EMPTY && !target.detail.isAfterLines)
    ? target.position
    : null;
}

/** Positions actions only on completed gestures; typing and scroll frames never measure layout. */
export function connectSelectionActions(
  connection: EditorSource & { inDiff(): boolean },
  prFile: () => boolean,
) {
  const { editor, model, session } = connection;
  const active = () =>
    editorContexts.get(session)?.editor === editor &&
    sessionInfo(session)?.agentSurface === "structured";
  const highlight = editor.createDecorationsCollection();
  const actions = createSelectionActions(
    conversationSelections(session, undefined),
    () => null,
    (open) => {
      if (!open) highlight.clear();
    },
  );
  const lineActions = (at: monaco.IPosition, pointerX: number | null): boolean => {
    const line = at.lineNumber;
    if (!active() || !prFile()) return false;
    if (pointerX === null) editor.focus();
    if (!model.getLineContent(line).trim()) {
      if (pointerX !== null) return false;
      notify("info", "Move to a nonblank line to ask the agent.", "ask-about-line");
      return true;
    }
    const point = editorSelectionPoint(editor, at);
    if (!point) return false;
    const range = new monaco.Range(line, 1, line, model.getLineMaxColumn(line));
    const opened = actions.line(
      line,
      pointerX === null ? "question" : "toolbar",
      selectionExcerpt(model, range),
      { ...point, x: pointerX ?? point.x },
      editorSelectionSender(connection, range, "code"),
    );
    if (opened)
      highlight.set([{ range, options: { isWholeLine: true, className: "weavie-agent-line" } }]);
    return opened;
  };
  const click = (down: monaco.editor.IEditorMouseEvent, up: monaco.editor.IEditorMouseEvent) => {
    const at = codePosition(up);
    return (
      at !== null &&
      codePosition(down)?.lineNumber === at.lineNumber &&
      Math.hypot(down.event.posx - up.event.posx, down.event.posy - up.event.posy) <= 5 &&
      editor.getSelections()?.length === 1 &&
      connection.inDiff() &&
      lineActions(at, up.event.posx)
    );
  };
  const unwatch = watchSelectionGestures(
    editor,
    { clear: actions.clear, moved: actions.moved, click },
    (selection, point) => {
      if (active())
        actions.show(
          selectionExcerpt(model, selection),
          point,
          editorSelectionSender(connection, selection, "code"),
        );
    },
  );
  return {
    ask: (lineNumber: number) => lineActions({ lineNumber, column: 1 }, null),
    dispose() {
      unwatch();
      actions.dispose();
    },
  };
}
