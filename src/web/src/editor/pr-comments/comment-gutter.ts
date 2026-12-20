// The "+" shown in the glyph margin of the hovered line when that line can take a PR comment; clicking it opens
// the line's comment box, as the Comment on Line command does.

import { keyHint } from "../../commands/key-hint";
import { findCommand } from "../../commands/registry";
import { CommandIds } from "../../commands/types";
import { monaco } from "../monaco-setup";

const CLASS = "weavie-pr-comment-add";
// Pointer positions Monaco reports for a view zone (a deleted row, a card) belong to a neighbouring line.
const ZONES = new Set([
  monaco.editor.MouseTargetType.CONTENT_VIEW_ZONE,
  monaco.editor.MouseTargetType.GUTTER_VIEW_ZONE,
]);

export function createCommentGutter(
  editor: monaco.editor.IStandaloneCodeEditor,
  commentable: (line: number) => boolean,
  comment: (line: number) => void,
): () => void {
  const mark = editor.createDecorationsCollection();
  const shown = (): number | undefined => mark.getRange(0)?.startLineNumber;
  const show = (line: number | undefined): void => {
    // The "+" is offered once the command it runs is in the catalog, and is titled by it.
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
                glyphMarginHoverMessage: { value: `${title}${keyHint(CommandIds.prComment)}` },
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
        line !== undefined && !ZONES.has(event.target.type) && commentable(line) ? line : undefined,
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
      comment(line);
    }),
  ];
  return () => {
    for (const subscription of subscriptions) subscription.dispose();
    mark.clear();
  };
}
