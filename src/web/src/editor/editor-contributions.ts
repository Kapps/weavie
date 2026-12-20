import type * as monaco from "monaco-editor";
import { type ClientSession, isSelected } from "../bridge";
import { noteSelectionChange, registerSelectionSource } from "../commands/selection";
import { createSymbolSource } from "../symbols/symbol-source";
import { activeEditorMessage } from "./active-editor-message";
import { settledContentVersion } from "./content-version";
import { editorContexts, type TextEditorConnection } from "./editor-context";
import { connectSelectionActions } from "./editor-selection-actions";
import { clearEditorStatus, setEditorStatus } from "./editor-status-store";
import { createGitBlame } from "./git-blame";
import { createInlineReplies } from "./inline-replies/inline-reply-controller";
import type { TextLocation } from "./nav-history";
import { createCommentGutter } from "./pr-comments/comment-gutter";
import { createPrComments } from "./pr-comments/pr-comment-controller";
import { createReviewHints } from "./review-hints/review-hint-controller";
import { sharedReviseMarks } from "./revise-marks";
import { SESSION_FILE_SCHEME } from "./session-uri-owner";
import { createSpellCheck } from "./spell-check";
import type { TabOwner } from "./tab-owner";
import type { CardScrollOwner } from "./zone-cards";

/** Shared text behavior is installed once per exact editor/model binding, including virtualized sections. */
export function connectTextEditor(options: {
  session: ClientSession;
  tab: TabOwner;
  editor: monaco.editor.IStandaloneCodeEditor;
  model: monaco.editor.ITextModel;
  scrollOwner: CardScrollOwner;
  capture(): TextLocation | undefined;
  restore(location: TextLocation): void;
}): { connection: TextEditorConnection; dispose(): void } {
  const { editor, model, session, scrollOwner } = options;
  const lifetime = new AbortController();
  const settled = settledContentVersion(model);
  const prComments = createPrComments(session, editor, model, settled.version, scrollOwner);
  const connection: TextEditorConnection = {
    ...options,
    signal: lifetime.signal,
    symbols: createSymbolSource(session, model, lifetime.signal),
    blame: createGitBlame(editor),
    spelling: createSpellCheck(editor),
    selectionActions: connectSelectionActions(options),
    prComments,
    reviewHints: createReviewHints(session, editor, model, prComments, settled.version),
  };
  const unregister = editorContexts.register(connection);
  const disposeGutter = createCommentGutter(connection);
  const offInlineReplies = createInlineReplies(
    session,
    editor,
    model,
    settled.version,
    scrollOwner,
  );
  const offRevise = sharedReviseMarks.attach(connection);
  const key = `editor:${editor.getId()}`;
  const offSelection = registerSelectionSource(key, () => {
    if (editorContexts.get(session) !== connection) return "";
    const selection = editor.getSelection();
    return selection === null ? "" : model.getValueInRange(selection);
  });
  const publish = (): void => {
    if (editorContexts.get(session) !== connection) return;
    const selection = editor.getSelection();
    if (model.uri.scheme === SESSION_FILE_SCHEME) {
      session.feature("editor").publish("activeChanged", activeEditorMessage(model, selection));
    }
    const position = editor.getPosition();
    if (isSelected(session) && position !== null) {
      setEditorStatus(connection, {
        line: position.lineNumber,
        column: position.column,
        selectionCount: (editor.getSelections() ?? []).reduce(
          (count, range) => count + model.getValueInRange(range).length,
          0,
        ),
        eol: model.getEOL() === "\r\n" ? "CRLF" : "LF",
      });
    }
    noteSelectionChange(key);
    editorContexts.changed(connection);
  };
  const subscriptions = [
    editor.onContextMenu(({ event }) => {
      event.preventDefault();
      event.stopPropagation();
      editor.focus();
      editorContexts.openMenu(connection, { x: event.posx, y: event.posy });
    }),
    editor.onDidFocusEditorText(() => {
      editorContexts.activate(connection);
      publish();
    }),
    editor.onDidChangeCursorSelection(publish),
    editor.onDidScrollChange(() => editorContexts.changed(connection)),
  ];
  publish();
  return {
    connection,
    dispose: () => {
      clearEditorStatus(connection);
      lifetime.abort();
      unregister();
      offRevise();
      disposeGutter();
      connection.selectionActions.dispose();
      offInlineReplies();
      offSelection();
      for (const subscription of subscriptions) subscription.dispose();
      connection.blame.dispose();
      connection.spelling.dispose();
      connection.prComments.dispose();
      connection.reviewHints.dispose();
      settled.dispose();
    },
  };
}
