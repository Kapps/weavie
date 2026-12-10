// The test blocks of a reviewed test file: found from the file's test.profile rule and the language server's symbols,
// and drawn with Monaco's fold chevrons plus the counts of what each closed test hides.

import type { Accessor } from "solid-js";
import { currentEditorOptions, onEditorOptionsChanged } from "../../editor-options";
import type { TestRule } from "../../tests/test-profile";
import {
  documentTestHits,
  onDocumentSymbolProvidersChanged,
  smallestTests,
} from "../../tests/test-symbols";
import { monaco } from "../monaco-setup";
import type { ReviewCollapse } from "./review-context";
import type { ReviewTest } from "./review-store";

/** The decorations lane a test file's editor widens to, so a fold chevron fits beside the diff's gutter edge. */
export const TEST_LANE_WIDTH = 20;

export interface ReviewTests {
  /** False until a test file's tests are first known, so its first layout is already collapsed. */
  ready(): boolean;
  /** The tests to collapse: none while the setting is off. */
  current(): readonly ReviewTest[];
  /** Draws a chevron on each shown test, and the counts after each closed test's name. */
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
  tests: Accessor<readonly ReviewTest[]>;
  setTests: (tests: readonly ReviewTest[]) => void;
  /** Re-applies the file's collapsed lines after the tests or the setting changed. */
  onChange: () => void;
}): ReviewTests {
  const { editor, model, rule } = options;
  const decorations = editor.createDecorationsCollection();
  let enabled = currentEditorOptions().reviewCollapseTests;
  let ready = rule === undefined;
  let found: number | undefined;
  let token = 0;
  let disposed = false;
  let drawn: ReviewCollapse = { context: [], folded: [], opened: [] };
  const load = async (): Promise<void> => {
    if (rule === undefined) return;
    const mine = ++token;
    found = model.getVersionId();
    const hits = smallestTests(await documentTestHits(model, rule));
    if (mine !== token || disposed) return;
    const previous = options.tests();
    ready = true;
    options.setTests(
      hits.map(({ fullRange }) => ({
        start: fullRange.startLineNumber,
        end: fullRange.endLineNumber,
        open: previous.some((test) => test.start === fullRange.startLineNumber && test.open),
      })),
    );
  };
  const toggle = (line: number): void =>
    options.setTests(
      options.tests().map((test) => (test.start === line ? { ...test, open: !test.open } : test)),
    );
  void load();
  const unsubscribe = [
    // A language server that starts after the file mounts registers its symbols then.
    onDocumentSymbolProvidersChanged(() => void load()),
    onEditorOptionsChanged((next) => {
      if (next.reviewCollapseTests === enabled) return;
      enabled = next.reviewCollapseTests;
      options.onChange();
    }),
  ];
  return {
    ready: () => ready,
    current: () => (enabled ? options.tests() : []),
    draw: (collapse) => {
      drawn = collapse;
      const chevron = (line: number, icon: string): monaco.editor.IModelDeltaDecoration => ({
        range: new monaco.Range(line, 1, line, 1),
        options: { firstLineDecorationClassName: `codicon ${icon}` },
      });
      decorations.set([
        ...collapse.opened.map((line) => chevron(line, "codicon-folding-expanded")),
        ...collapse.folded.flatMap(({ line, added, removed }) => {
          const end = model.getLineMaxColumn(line);
          return [
            chevron(line, "codicon-folding-collapsed"),
            {
              range: new monaco.Range(line, 1, line, end),
              options: {
                after: {
                  content: ` ⋯${count(added, "+")}${count(removed, "−")} `,
                  inlineClassName: "review-test-fold",
                  cursorStops: monaco.editor.InjectedTextCursorStops.None,
                },
              },
            },
          ];
        }),
      ]);
    },
    openAt: (line) => {
      const test = drawn.folded.find(({ body }) => body.start <= line && line <= body.end);
      if (test !== undefined) toggle(test.line);
      return test !== undefined;
    },
    click: (event) => {
      const { target } = event;
      const line = target.position?.lineNumber;
      if (line === undefined) return false;
      const folded = drawn.folded.some((test) => test.line === line);
      // The counts sit past the name line's last character.
      const onCounts =
        folded &&
        (target.type === monaco.editor.MouseTargetType.CONTENT_TEXT ||
          target.type === monaco.editor.MouseTargetType.CONTENT_EMPTY) &&
        target.position!.column >= model.getLineMaxColumn(line);
      const onChevron =
        target.type === monaco.editor.MouseTargetType.GUTTER_LINE_DECORATIONS &&
        (folded || drawn.opened.includes(line));
      if (!onCounts && !onChevron) return false;
      toggle(line);
      return true;
    },
    refresh: () => {
      if (found !== undefined && found !== model.getVersionId()) void load();
    },
    dispose: () => {
      disposed = true;
      for (const stop of unsubscribe) stop();
      decorations.clear();
    },
  };
}
