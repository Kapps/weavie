// The "+" shown in the glyph margin of the hovered line when that line can take a PR comment; clicking it opens
// the line's comment box, as the Comment on Line command does.

import { type Accessor, createEffect, onCleanup } from "solid-js";
import { keyHint } from "../../commands/key-hint";
import { findCommand } from "../../commands/registry";
import { CommandIds } from "../../commands/types";
import { monaco } from "../monaco-setup";

const SHOWN = "weavie-pr-comment-add";
const IDLE = "weavie-pr-comment-add-idle";
// Pointer positions Monaco reports for a view zone (a deleted row, a card) belong to a neighbouring line.
const ZONES = new Set([
  monaco.editor.MouseTargetType.CONTENT_VIEW_ZONE,
  monaco.editor.MouseTargetType.GUTTER_VIEW_ZONE,
]);

/** Runs inside the caller's reactive root; the mark lives while `enabled` holds. */
export function createCommentGutter(
  editor: monaco.editor.IStandaloneCodeEditor,
  enabled: Accessor<boolean>,
  commentable: (line: number) => boolean,
  comment: (line: number) => void,
): void {
  // The mark is never removed while enabled, only hidden, so its persisted lane keeps the "+" beside other glyph
  // marks (review hints) without the gutter resizing as the pointer moves.
  const mark = editor.createDecorationsCollection();
  let shown = false;
  // The "+" is offered once the command it runs is in the catalog, and is titled by it.
  const place = (line: number, title: string | null): void => {
    shown = title !== null;
    mark.set([
      {
        range: new monaco.Range(line, 1, line, 1),
        options: {
          glyphMarginClassName: title !== null ? SHOWN : IDLE,
          glyphMargin: { position: monaco.editor.GlyphMarginLane.Left, persistLane: true },
          glyphMarginHoverMessage:
            title !== null ? { value: `${title}${keyHint(CommandIds.prComment)}` } : null,
          stickiness: monaco.editor.TrackedRangeStickiness.NeverGrowsWhenTypingAtEdges,
        },
      },
    ]);
  };
  const line = (): number => mark.getRange(0)?.startLineNumber ?? 1;
  createEffect(() => {
    if (!enabled()) return;
    place(1, null);
    const subscriptions = [
      editor.onMouseMove((event) => {
        const target = event.target.position?.lineNumber;
        const title =
          target !== undefined && !ZONES.has(event.target.type) && commentable(target)
            ? (findCommand(CommandIds.prComment)?.title ?? null)
            : null;
        if ((title !== null) !== shown || (title !== null && target !== line()))
          place(target ?? line(), title);
      }),
      editor.onMouseLeave(() => shown && place(line(), null)),
      editor.onMouseDown((event) => {
        if (!shown || event.target.element?.classList.contains(SHOWN) !== true) return;
        event.event.preventDefault();
        comment(line());
      }),
    ];
    onCleanup(() => {
      for (const subscription of subscriptions) subscription.dispose();
      mark.clear();
      shown = false;
    });
  });
}
