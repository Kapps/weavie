// The test blocks of a reviewed test file: found from the file's test.profile rule and the language server's symbols,
// tracked through edits, and drawn with Monaco's fold chevrons plus the counts of what each closed test hides.

import { type Accessor, createEffect, createRoot, on } from "solid-js";
import { CancellationTokenSource } from "vscode-jsonrpc";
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
  /** The rule that makes this file a test file; undefined for any other file. Tracked, so a late or changed profile
   * or workspace root applies to a file already showing. */
  rule: Accessor<TestRule | undefined>;
  /** The tests on show and whether the reader opened each, kept by the review for as long as it is open. */
  tests: Accessor<readonly ReviewTest[]>;
  setTests: (tests: readonly ReviewTest[]) => void;
  /** The lines of this file a review hint or comment points at; a test opens when one first points into it. */
  pointed: Accessor<readonly number[]>;
  /** Re-applies the file's collapsed lines after the tests or the setting changed. */
  onChange: () => void;
}): ReviewTests {
  const { editor, model } = options;
  let rule = options.rule();
  const decorations = editor.createDecorationsCollection();
  // One tracked range per found test, so a test keeps its lines while the text above it changes.
  const ranges = editor.createDecorationsCollection();
  // Undefined until this mount finds its tests, which tells a file not searched yet from one with none.
  let names: string[] | undefined;
  const plainLane = editor.getOption(monaco.editor.EditorOption.lineDecorationsWidth);
  const widen = (on: boolean): void =>
    editor.updateOptions({ lineDecorationsWidth: on ? TEST_LANE_WIDTH : plainLane });
  let active = rule !== undefined && currentEditorOptions().reviewCollapseTests;
  widen(active);
  let found: number | undefined;
  let request: CancellationTokenSource | undefined;
  let disposed = false;
  let drawn: ReviewCollapse = { context: [], folded: [], opened: [] };
  // Tests a hint or comment pointed into at the last layout, and those it newly opened that the review hasn't kept.
  // Kept by the review, so a remounted file doesn't reopen a test the reader closed.
  let pointedBefore = new Set(
    options
      .tests()
      .filter((test) => test.pointed)
      .map((test) => test.name),
  );
  const opening = new Set<string>();
  const load = async (): Promise<void> => {
    if (!active) return;
    request?.cancel();
    const mine = new CancellationTokenSource();
    request = mine;
    found = model.getVersionId();
    const hits = smallestTests(await documentTestHits(model, rule!, mine.token));
    if (request !== mine || mine.token.isCancellationRequested) return;
    // A repeated name is numbered, so two tests that share one keep their own open state.
    const seen = new Map<string, number>();
    names = hits.map(({ name }) => {
      const count = (seen.get(name) ?? 0) + 1;
      seen.set(name, count);
      return count === 1 ? name : `${name} #${count}`;
    });
    ranges.set(
      hits.map(({ fullRange }) => ({
        range: fullRange,
        options: {
          description: "review-test",
          stickiness: monaco.editor.TrackedRangeStickiness.NeverGrowsWhenTypingAtEdges,
        },
      })),
    );
    options.onChange();
  };
  const isOpen = (name: string): boolean =>
    opening.has(name) || options.tests().some((test) => test.name === name && test.open);
  const toggle = (name: string): void =>
    options.setTests(
      options.tests().map((test) => (test.name === name ? { ...test, open: !test.open } : test)),
    );
  // Turns collapsing on or off as the rule and the setting now say; a changed rule finds the tests again.
  const apply = (collapse: boolean, ruleChanged: boolean): void => {
    const now = rule !== undefined && collapse;
    if (now === active && !(now && ruleChanged)) return;
    if (now !== active) widen(now);
    active = now;
    if (now) {
      void load();
      return;
    }
    request?.cancel();
    names = undefined;
    ranges.clear();
    options.onChange();
  };
  void load();
  const unsubscribe = [
    // A language server that starts after the file mounts registers its symbols then.
    onDocumentSymbolProvidersChanged(() => void load()),
    onEditorOptionsChanged((next) => apply(next.reviewCollapseTests, false)),
    // A test.profile or workspace root that reaches the page after the file mounts applies then.
    createRoot((stop) => {
      createEffect(
        on(
          options.rule,
          (next) => {
            const changed = next !== rule;
            rule = next;
            apply(currentEditorOptions().reviewCollapseTests, changed);
          },
          { defer: true },
        ),
      );
      return stop;
    }),
  ];
  return {
    current: () => {
      // Until the tests are found, the pointed tests the review kept stand, so a remount doesn't reopen one.
      if (!active || names === undefined) return [];
      const lines = options.pointed();
      const pointed = new Set<string>();
      const tests = names.flatMap((name, index) => {
        const range = ranges.getRange(index);
        if (range === null) return [];
        const { startLineNumber: start, endLineNumber: end } = range;
        if (lines.some((line) => start < line && line <= end)) {
          pointed.add(name);
          if (!pointedBefore.has(name)) opening.add(name);
        }
        return [{ name, start, end, open: isOpen(name) }];
      });
      pointedBefore = pointed;
      return tests;
    },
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
      // Nothing shows until this mount finds its tests, which says nothing about the tests the review kept.
      if (active && names === undefined) return;
      // The review keeps only the tests on show, so Toggle All Tests acts on what the reader sees.
      const shown = [...collapse.opened, ...collapse.folded];
      const kept = options.tests();
      if (
        opening.size > 0 ||
        shown.length !== kept.length ||
        shown.some(
          (test) =>
            !kept.some(
              (held) => held.name === test.name && held.pointed === pointedBefore.has(test.name),
            ),
        )
      )
        queueMicrotask(() => {
          if (disposed) return;
          const next = shown.map(({ name }) => ({
            name,
            open: isOpen(name),
            pointed: pointedBefore.has(name),
          }));
          opening.clear();
          options.setTests(next);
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
      request?.cancel();
      for (const stop of unsubscribe) stop();
      decorations.clear();
      ranges.clear();
    },
  };
}
