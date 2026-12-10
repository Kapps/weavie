// The test blocks of a reviewed test file: found from the file's test.profile rule and the language server's symbols,
// tracked through edits, and drawn with Monaco's fold chevrons plus the counts of what each closed test hides.

import type { Accessor } from "solid-js";
import { currentEditorOptions, onEditorOptionsChanged } from "../../editor-options";
import type { TestRule } from "../../tests/test-profile";
import {
  documentTestHits,
  onDocumentSymbolProvidersChanged,
  smallestTests,
} from "../../tests/test-symbols";
import { monaco } from "../monaco-setup";
import type { ReviewCollapse, TestBlock } from "./review-context";
import type { ReviewTest } from "./review-store";

/** The decorations lane of a file collapsing its tests, so a fold chevron fits beside the diff's gutter edge. */
const TEST_LANE_WIDTH = 20;

export interface ReviewTests {
  /** False until a test file's tests are first known, so its first layout is already collapsed. */
  ready(): boolean;
  /** The file's tests where they sit now: none while the setting is off. */
  current(): readonly TestBlock[];
  /** Draws a chevron on each shown test and the counts after each closed one, and records which tests show. */
  draw(collapse: ReviewCollapse): void;
  /** Opens the closed test whose body holds `line`; false when none does. */
  openAt(line: number): boolean;
  /** Toggles the test a click on its chevron or counts lands on; false for any other click. */
  click(event: monaco.editor.IEditorMouseEvent): boolean;
  /** Finds the tests again when the text changed since they were found. */
  refresh(): void;
  dispose(): void;
}

const count = (lines: number, sign: string): string => (lines === 0 ? "" : ` ${sign}${lines}`);

export function createReviewTests(options: {
  editor: monaco.editor.ICodeEditor;
  model: monaco.editor.ITextModel;
  /** The rule that makes this file a test file; undefined for any other file. */
  rule: TestRule | undefined;
  /** The tests on show and whether the reader opened each, kept by the review for as long as it is open. */
  tests: Accessor<readonly ReviewTest[]>;
  setTests: (tests: readonly ReviewTest[]) => void;
  /** Re-applies the file's collapsed lines after the tests or the setting changed. */
  onChange: () => void;
}): ReviewTests {
  const { editor, model, rule } = options;
  const decorations = editor.createDecorationsCollection();
  // One tracked range per found test, so a test keeps its lines while the text above it changes.
  const ranges = editor.createDecorationsCollection();
  let names: string[] = [];
  const plainLane = editor.getOption(monaco.editor.EditorOption.lineDecorationsWidth);
  const widen = (on: boolean): void =>
    editor.updateOptions({ lineDecorationsWidth: on ? TEST_LANE_WIDTH : plainLane });
  let active = rule !== undefined && currentEditorOptions().reviewCollapseTests;
  widen(active);
  let ready = !active;
  let found: number | undefined;
  let token = 0;
  let disposed = false;
  let drawn: ReviewCollapse = { context: [], folded: [], opened: [] };
  const load = async (): Promise<void> => {
    if (!active) return;
    const mine = ++token;
    found = model.getVersionId();
    const hits = smallestTests(await documentTestHits(model, rule!));
    if (mine !== token || disposed) return;
    names = hits.map((hit) => hit.name);
    ranges.set(
      hits.map(({ fullRange }) => ({
        range: fullRange,
        options: {
          description: "review-test",
          stickiness: monaco.editor.TrackedRangeStickiness.NeverGrowsWhenTypingAtEdges,
        },
      })),
    );
    ready = true;
    options.onChange();
  };
  const isOpen = (name: string): boolean =>
    options.tests().some((test) => test.name === name && test.open);
  const toggle = (name: string): void =>
    options.setTests(
      options.tests().map((test) => (test.name === name ? { ...test, open: !test.open } : test)),
    );
  void load();
  const unsubscribe = [
    // A language server that starts after the file mounts registers its symbols then.
    onDocumentSymbolProvidersChanged(() => void load()),
    onEditorOptionsChanged((next) => {
      const now = rule !== undefined && next.reviewCollapseTests;
      if (now === active) return;
      active = now;
      widen(now);
      if (now) {
        void load();
        return;
      }
      token++;
      names = [];
      ranges.clear();
      options.onChange();
    }),
  ];
  return {
    ready: () => ready,
    current: () =>
      active
        ? names.flatMap((name, index) => {
            const range = ranges.getRange(index);
            return range === null
              ? []
              : [
                  {
                    name,
                    start: range.startLineNumber,
                    end: range.endLineNumber,
                    open: isOpen(name),
                  },
                ];
          })
        : [],
    draw: (collapse) => {
      drawn = collapse;
      const chevron = (line: number, icon: string): monaco.editor.IModelDeltaDecoration => ({
        range: new monaco.Range(line, 1, line, 1),
        options: { firstLineDecorationClassName: `codicon ${icon}` },
      });
      decorations.set([
        ...collapse.opened.map(({ line }) => chevron(line, "codicon-folding-expanded")),
        ...collapse.folded.flatMap(({ line, added, removed }) => [
          chevron(line, "codicon-folding-collapsed"),
          {
            range: new monaco.Range(line, 1, line, model.getLineMaxColumn(line)),
            options: {
              after: {
                content: ` ⋯${count(added, "+")}${count(removed, "−")} `,
                inlineClassName: "review-test-fold",
                cursorStops: monaco.editor.InjectedTextCursorStops.None,
              },
            },
          },
        ]),
      ]);
      // The review keeps only the tests on show, so Toggle All Tests acts on what the reader sees.
      const shown = [...collapse.opened, ...collapse.folded];
      const kept = options.tests();
      if (
        shown.length !== kept.length ||
        shown.some((test) => !kept.some((held) => held.name === test.name))
      )
        queueMicrotask(() => {
          if (!disposed) options.setTests(shown.map(({ name }) => ({ name, open: isOpen(name) })));
        });
    },
    openAt: (line) => {
      const test = drawn.folded.find(({ body }) => body.start <= line && line <= body.end);
      if (test !== undefined) toggle(test.name);
      return test !== undefined;
    },
    click: (event) => {
      const { target } = event;
      const line = target.position?.lineNumber;
      // Monaco captures the pointer on its lines layer, so the counts are found under the pointer itself.
      const { clientX, clientY } = event.event.browserEvent;
      const onCounts =
        editor
          .getDomNode()
          ?.ownerDocument.elementFromPoint(clientX, clientY)
          ?.closest(".review-test-fold") != null;
      const onChevron = target.type === monaco.editor.MouseTargetType.GUTTER_LINE_DECORATIONS;
      const test = [...drawn.folded, ...drawn.opened].find((shown) => shown.line === line);
      if (test === undefined || !(onCounts || onChevron)) return false;
      toggle(test.name);
      return true;
    },
    refresh: () => {
      if (found !== undefined && found !== model.getVersionId()) void load();
    },
    dispose: () => {
      disposed = true;
      for (const stop of unsubscribe) stop();
      decorations.clear();
      ranges.clear();
    },
  };
}
