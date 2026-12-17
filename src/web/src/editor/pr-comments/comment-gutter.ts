import { keyHint } from "../../commands/key-hint";
import { findCommand } from "../../commands/registry";
import { CommandIds } from "../../commands/types";
import { editorContexts, type TextEditorConnection } from "../editor-context";
import { monaco } from "../monaco-setup";

const CLASS = "weavie-pr-comment-add";
// Pointer positions Monaco reports for a view zone (a deleted row, a card) belong to a neighbouring line.
const ZONES = new Set([
  monaco.editor.MouseTargetType.CONTENT_VIEW_ZONE,
  monaco.editor.MouseTargetType.GUTTER_VIEW_ZONE,
]);

export function createCommentGutter(connection: TextEditorConnection): () => void {
  const { editor, prComments, selectionActions } = connection;
  const mark = editor.createDecorationsCollection();
  const shown = (): number | undefined => mark.getRange(0)?.startLineNumber;
  const show = (line: number | undefined): void => {
    const title = findCommand(CommandIds.prComment)?.title;
    const target = title === undefined ? undefined : line;
    if (target === shown()) return;
    mark.set(
      target === undefined
        ? []
        : [
            {
              range: new monaco.Range(target, 1, target, 1),
              options: {
                glyphMarginClassName: CLASS,
                glyphMarginHoverMessage: {
                  value: selectionActions.available()
                    ? "Ask agent or comment on PR"
                    : `${title}${keyHint(CommandIds.prComment)}`,
                },
                stickiness: monaco.editor.TrackedRangeStickiness.NeverGrowsWhenTypingAtEdges,
              },
            },
          ],
    );
  };
  const subscriptions = [
    editor.onMouseMove((event) => {
      const line = event.target.position?.lineNumber;
      show(
        line !== undefined &&
          !ZONES.has(event.target.type) &&
          prComments.commentable() &&
          (selectionActions.available() || prComments.newCommentBlocked(line) === null)
          ? line
          : undefined,
      );
    }),
    editor.onMouseLeave(() => show(undefined)),
    editor.onMouseDown((event) => {
      const line = shown();
      if (
        !event.event.leftButton ||
        line === undefined ||
        event.target.element?.classList.contains(CLASS) !== true
      )
        return;
      event.event.preventDefault();
      if (selectionActions.available()) {
        editor.focus();
        editor.setPosition({ lineNumber: line, column: 1 });
        editorContexts.openMenu(connection, {
          x: event.event.posx,
          y: event.event.posy,
          gutterLine: line,
        });
      } else {
        prComments.comment(line, "");
      }
    }),
  ];
  return () => {
    for (const subscription of subscriptions) subscription.dispose();
    mark.clear();
  };
}
