import type { SelectionActions, SelectionPoint } from "../agent/selection-actions";
import type { monaco } from "./monaco-setup";

export const plainEditorPress = (event: monaco.editor.IEditorMouseEvent): boolean => {
  const { leftButton, shiftKey, ctrlKey, metaKey, altKey } = event.event;
  return leftButton && !shiftKey && !ctrlKey && !metaKey && !altKey;
};

export function editorSelectionPoint(
  editor: monaco.editor.ICodeEditor,
  at: monaco.IPosition,
): SelectionPoint | null {
  const position = editor.getScrolledVisiblePosition(at);
  const source = editor.getDomNode();
  if (position === null || source === null) return null;
  const rect = source.getBoundingClientRect();
  return { x: rect.left + position.left, y: rect.top + position.top + position.height, source };
}

/**
 * Shows `actions` for a selection once a gesture completes it (mouse-up or key-up after it changed), never per drag
 * step; scrolling it away or editing the text clears them. Only the actions it showed: an editor being built beside
 * another surface's selection leaves that one's alone.
 */
export function watchSelectionGestures(
  editor: monaco.editor.ICodeEditor,
  actions: Pick<SelectionActions, "clear" | "moved"> & {
    click?: (down: monaco.editor.IEditorMouseEvent, up: monaco.editor.IEditorMouseEvent) => boolean;
  },
  show: (selection: monaco.Selection, point: SelectionPoint) => void,
): () => void {
  let changed = false;
  // A thread below the anchor can resize the editor without moving the toolbar's line.
  const top = (at: monaco.IPosition): number =>
    editor.getTopForPosition(at.lineNumber, at.column) - editor.getScrollTop();
  const anchor = (at: monaco.IPosition) => ({ at, top: top(at), layout: editor.getLayoutInfo() });
  let shown: ReturnType<typeof anchor> | null = null;
  const clear = (): void => {
    if (shown) actions.clear();
    shown = null;
  };
  const completed = (): void => {
    if (!changed) return;
    changed = false;
    const selection = editor.getSelection();
    if (selection === null || selection.isEmpty()) {
      clear();
      return;
    }
    const at = selection.getPosition();
    const point = editorSelectionPoint(editor, at);
    if (point === null) return;
    shown = anchor(at);
    show(selection, point);
  };
  let pressed: monaco.editor.IEditorMouseEvent | null = null;
  const disposables = [
    editor.onDidChangeCursorSelection(() => {
      changed = true;
      clear();
    }),
    editor.onDidScrollChange((event) => {
      if (shown && (event.scrollLeftChanged || top(shown.at) !== shown.top)) actions.moved();
    }),
    editor.onDidLayoutChange((layout) => {
      if (!shown) return;
      if (
        layout.contentLeft !== shown.layout.contentLeft ||
        layout.contentWidth !== shown.layout.contentWidth ||
        layout.height <= shown.top ||
        top(shown.at) !== shown.top
      )
        actions.moved();
    }),
    editor.onMouseUp((event) => {
      const down = pressed;
      pressed = null;
      completed();
      const selection = editor.getSelection();
      if (down && selection?.isEmpty() && actions.click?.(down, event)) {
        shown = anchor(selection.getPosition());
      }
    }),
    editor.onKeyUp(completed),
    editor.onDidChangeModelContent(clear),
  ];
  if (actions.click) {
    disposables.push(
      editor.onMouseDown((event) => {
        pressed = plainEditorPress(event) ? event : null;
      }),
    );
  }
  return () => {
    for (const disposable of disposables) disposable.dispose();
  };
}

/** Makes a triple-click in inline code select that code, where the browser takes the whole line around it. */
export function installInlineCodeSelection(): () => void {
  const onMouseDown = (event: MouseEvent): void => {
    if (event.button !== 0 || event.detail < 3 || event.defaultPrevented) return;
    // The composed path reaches inside a source page's shadow root.
    const code = (event.composedPath()[0] as Element).closest("code");
    if (code === null || code.closest("pre") !== null) return;
    event.preventDefault();
    document.getSelection()?.selectAllChildren(code);
  };
  document.addEventListener("mousedown", onMouseDown);
  return () => document.removeEventListener("mousedown", onMouseDown);
}

/** `range` cut to the drawn text it selects: a whole line's selection ends at the start of the block after it. */
function selectedText(range: Range): Range | null {
  const texts = document.createNodeIterator(range.commonAncestorContainer, NodeFilter.SHOW_TEXT);
  let cut: Range | null = null;
  for (let node = texts.nextNode() as Text | null; node; node = texts.nextNode() as Text | null) {
    if (!range.intersectsNode(node)) continue;
    const from = node === range.startContainer ? range.startOffset : 0;
    const to = node === range.endContainer ? range.endOffset : node.length;
    if (node.data.slice(from, to).trim() === "" || !node.parentElement?.checkVisibility()) continue;
    if (cut === null) {
      cut = document.createRange();
      cut.setStart(node, from);
    }
    cut.setEnd(node, to);
  }
  return cut;
}

/**
 * Calls `show` with the text selected on the page once a pointer-up anywhere, or a key-up in `host`, completes a
 * selection wholly inside `host`, and `clear` when a key-up leaves none there. A drag that selects from `host` stays in
 * the view that scrolls it.
 */
export function watchDomSelectionGestures(
  host: HTMLElement,
  show: (range: Range, text: string) => void,
  clear: () => void,
): () => void {
  const listening = new AbortController();
  const { signal } = listening;
  const ends = () => {
    const at = document.getSelection();
    return [at?.anchorNode, at?.anchorOffset, at?.focusNode, at?.focusOffset];
  };
  let before = ends();
  const changed = (): boolean => ends().some((end, index) => end !== before[index]);
  // Only a gesture that changed the selection completes one: a press elsewhere leaves the last one selected.
  const completed = (): boolean => {
    const done = changed();
    before = ends();
    return done;
  };
  const offer = (): boolean => {
    const selection = document.getSelection();
    const text = selection?.toString().trim();
    if (!selection || !text) return false;
    const range = selectedText(selection.getRangeAt(0));
    if (!range || !host.contains(range.startContainer) || !host.contains(range.endContainer))
      return false;
    show(range, text);
    return true;
  };
  document.addEventListener("pointerdown", completed, { capture: true, signal });
  document.addEventListener(
    "pointermove",
    (event) => {
      if (event.buttons === 0 || !changed()) return;
      const selection = document.getSelection();
      if (!selection || selection.isCollapsed || !host.contains(selection.anchorNode)) return;
      // A captured pointer selects nothing outside what captured it. A drag captured already is its owner's.
      if (!(event.target as Element).hasPointerCapture(event.pointerId))
        host.closest(".agent-body")!.setPointerCapture(event.pointerId);
    },
    { signal },
  );
  document.addEventListener("pointerup", () => void (completed() && offer()), { signal });
  host.addEventListener("keyup", () => void (completed() && !offer() && clear()), { signal });
  return () => listening.abort();
}
