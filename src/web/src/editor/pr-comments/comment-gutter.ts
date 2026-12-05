// The "+" shown in the glyph margin of the hovered line when that line can take a PR comment; clicking it opens
// the line's comment box, as the Comment on Line command does.

import { keyHint } from "../../commands/key-hint";
import { CommandIds } from "../../commands/types";
import { monaco } from "../monaco-setup";

const CLASS = "weavie-pr-comment-add";

export function createCommentGutter(
  editor: monaco.editor.IStandaloneCodeEditor,
  commentable: (line: number) => boolean,
  comment: (line: number) => void,
): () => void {
  const mark = editor.createDecorationsCollection();
  let shown: number | null = null;
  const show = (line: number | null): void => {
    if (line === shown) return;
    shown = line;
    mark.set(
      line === null
        ? []
        : [{ range: new monaco.Range(line, 1, line, 1), options: { glyphMarginClassName: CLASS } }],
    );
  };
  // A line whose glyph cell already holds a mark (a review hint) keeps it; the "+" would cover it.
  const free = (line: number): boolean =>
    !(editor.getLineDecorations(line) ?? []).some(
      (decoration) =>
        decoration.options.glyphMarginClassName != null &&
        !decoration.options.glyphMarginClassName.includes(CLASS),
    );
  const onAdd = (event: monaco.editor.IEditorMouseEvent): boolean =>
    event.target.element?.classList.contains(CLASS) === true;
  const subscriptions = [
    editor.onMouseMove((event) => {
      const line = event.target.position?.lineNumber ?? null;
      show(line !== null && commentable(line) && free(line) ? line : null);
      if (onAdd(event))
        event.target.element!.title = `Comment on Line${keyHint(CommandIds.prComment)}`;
    }),
    editor.onMouseLeave(() => show(null)),
    editor.onMouseDown((event) => {
      if (shown === null || !onAdd(event)) return;
      event.event.preventDefault();
      comment(shown);
    }),
  ];
  return () => {
    for (const subscription of subscriptions) subscription.dispose();
    mark.clear();
  };
}
