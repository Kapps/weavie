// A walkthrough code block: a read-only editor on the live file, its recorded lines mapped onto the file now and the
// diff from the first copy painted in. Folds are the code view's bands; notes and questions are cards between lines.

import {
  type Accessor,
  createEffect,
  createMemo,
  createRoot,
  createSignal,
  type JSX,
  Match,
  Show,
  Switch,
} from "solid-js";
import type { WalkthroughCode, WalkthroughFile } from "../../bridge";
import { type CodeBand, createCodeView } from "../../editor/code-view";
import { settledContentVersion } from "../../editor/content-version";
import { diffLines, type LineChanges, mapFirstLine, mapLine } from "../../editor/line-anchor";
import { monaco } from "../../editor/monaco-setup";
import { MORE_LINES_LABEL, moreLinesTitle } from "../../editor/more-lines";
import { DiffComputer } from "../../editor/review/diff-computer";
import { computeDiffMarkers, type DiffMarkers } from "../../editor/review/diff-markers";
import { createDiffPaint } from "../../editor/review/diff-zones";
import { selectionExcerpt, selectionQuote } from "../../editor/selection-excerpt";
import { watchSelectionGestures } from "../../editor/selection-gestures";
import { createZoneCards, type ZoneCard } from "../../editor/zone-cards";
import type { SelectionActions, SelectionPoint } from "../selection-actions";

const HIDDEN_AREAS_SOURCE = "weavie.walkthrough";

/** A question's card under a block line; `line` is numbered in the block's recorded copy. */
export interface QuestionCard {
  key: string;
  line: number;
  quote: string;
  render: () => JSX.Element;
}

type LineCard =
  | { kind: "note"; key: string; line: number; text: string; was: string | null; indent: number }
  | ({ kind: "question" } & QuestionCard);

/** Lines shown outside a block's own, above and below it. */
export interface MoreLines {
  above: number;
  below: number;
}

export const NO_MORE_LINES: MoreLines = { above: 0, below: 0 };

/** The model a block shows: the live file, or, once the file is gone, a copy of what it recorded. */
export interface BlockModel {
  model: monaco.editor.ITextModel;
  deleted: boolean;
}

interface WalkthroughCodeOptions {
  mount: HTMLElement;
  code: WalkthroughCode;
  file: WalkthroughFile;
  source: (hash: string) => Promise<string>;
  /** The live file's model, or with `asCopy` (or once the file is gone) a copy holding the recorded text. */
  open: (code: WalkthroughCode, copy: string, asCopy: boolean) => Promise<BlockModel>;
  /** The block must be built again: the file grew too large to compare with its copy. */
  remount: () => void;
  /** The folds the reader opened, by first line. */
  openFolds: Accessor<ReadonlySet<number>>;
  toggleFold: (from: number) => void;
  /** The lines the reader loaded outside the block, on each side. */
  more: Accessor<MoreLines>;
  showMore: (side: keyof MoreLines) => void;
  questions: Accessor<readonly QuestionCard[]>;
  actions: Pick<SelectionActions, "clear" | "moved">;
  /** The reader selected `text`, ending on `line` of the recorded copy. */
  onSelect: (text: string, quote: string, line: number, point: SelectionPoint) => void;
  onNotices: (notices: readonly string[]) => void;
}

// Whether `live` can be compared with the recorded copy.
function comparable(copy: string, live: string): boolean {
  try {
    diffLines(copy, live);
    return true;
  } catch {
    return false;
  }
}

const sameSet = (a: ReadonlySet<number>, b: ReadonlySet<number>): boolean =>
  a.size === b.size && [...a].every((value) => b.has(value));

/** A built block: whether it shows the recorded copy of a deleted file, and how to dispose it. */
export interface BuiltBlock {
  deleted: boolean;
  dispose: () => void;
}

/** Loads a block's sources. The current build mounts the editor synchronously. */
export async function prepareWalkthroughCode(
  options: WalkthroughCodeOptions,
): Promise<() => BuiltBlock> {
  const { code, file } = options;
  const [copy, before, afterText] = await Promise.all([
    options.source(code.source),
    options.source(file.before),
    file.after ? options.source(file.after) : null,
  ]);
  const opened = await options.open(code, copy, false);
  const deleted = opened.deleted;
  // A file too large to compare shows the copy it recorded, as a deleted one does.
  const tooLarge = !deleted && !comparable(copy, opened.model.getValue());
  const { model } = tooLarge ? await options.open(code, copy, true) : opened;
  return () => mountWalkthroughCode(options, { model, deleted, tooLarge, copy, before, afterText });
}

interface WalkthroughSources extends BlockModel {
  tooLarge: boolean;
  copy: string;
  before: string;
  afterText: string | null;
}

function mountWalkthroughCode(
  options: WalkthroughCodeOptions,
  sources: WalkthroughSources,
): BuiltBlock {
  const { code, file, mount } = options;
  const { model, deleted, tooLarge, copy, before, afterText } = sources;
  const copied = deleted || tooLarge;
  const view = createCodeView({
    mount,
    widgetsParent: document.body,
    model,
    dimension: { width: mount.clientWidth, height: mount.clientHeight },
    overrides: () => ({
      readOnly: true,
      domReadOnly: true,
      glyphMargin: false,
      renderLineHighlight: "none",
      wordWrap: "on",
      wrappingIndent: "deepIndent",
      scrollbar: { vertical: "hidden", handleMouseWheel: false, alwaysConsumeMouseWheel: false },
      padding: { top: 4, bottom: 4 },
    }),
    hiddenSource: HIDDEN_AREAS_SOURCE,
    onHeight: (height) => {
      mount.style.height = `${height}px`;
    },
    onClick: () => {},
  });
  const { editor } = view;
  return createRoot((dispose) => {
    const settled = settledContentVersion(model);
    const live = createMemo(() => {
      settled.version();
      return model.getValue();
    });
    const openFolds = createMemo(() => options.openFolds(), new Set<number>(), {
      equals: sameSet,
    });
    const more = createMemo(() => options.more(), NO_MORE_LINES, {
      equals: (a, b) => a.above === b.above && a.below === b.below,
    });
    // The recorded copy mapped onto the file now; null once an edit makes it too large to compare.
    const map = createMemo((): LineChanges | null => {
      if (copied) return [];
      try {
        return diffLines(copy, live());
      } catch {
        return null;
      }
    });
    createEffect(() => {
      if (map() === null) options.remount();
    });
    const at = (line: number) => mapLine(map() ?? [], line);
    // A span of the copy where it is now: from the start of its first line's replacement to its last line's end.
    const span = (from: number, to: number) => {
      const first = mapFirstLine(map() ?? [], from);
      return { first, last: Math.max(first, at(to).afterLine) };
    };
    const copyLines = copy.split(/\r?\n/);
    // A question names the copy's line at or above it; its quote finds a line added or rewritten below that since,
    // up to the next line the copy still has.
    const questionLine = (question: QuestionCard): number => {
      const from = at(question.line).afterLine;
      let next = question.line + 1;
      while (next <= copyLines.length && !at(next).exact) next++;
      const before = next <= copyLines.length ? at(next).afterLine - 1 : model.getLineCount();
      for (let line = from; line <= before; line++) {
        if (model.getLineContent(line).includes(question.quote)) return line;
      }
      return from;
    };
    const questions = createMemo(() => options.questions(), [], {
      equals: (a, b) =>
        a.length === b.length &&
        a.every((card, index) => card.key === b[index]!.key && card.line === b[index]!.line),
    });
    // The live lines shown: the block, the lines loaded around it and any line asked about, less its closed folds.
    const shown = createMemo(() => {
      const block = span(code.from, code.to);
      // A question asked on a loaded line keeps that line shown.
      const asked = questions().map(questionLine);
      const first = Math.max(1, Math.min(block.first - more().above, ...asked));
      const last = Math.min(model.getLineCount(), Math.max(block.last + more().below, ...asked));
      const folds = (code.folds ?? []).map((fold) => ({
        fold,
        open: openFolds().has(fold.from),
        from: span(fold.from, fold.to).first,
        to: span(fold.from, fold.to).last,
      }));
      return { first, last, folds };
    });
    const decorations = editor.createDecorationsCollection();
    const diffPaint = createDiffPaint(editor, (change) => editor.changeViewZones(change));
    // The diff from the first copy, from the review's worker; only the result for the text shown now is painted.
    const diffComputer = new DiffComputer();
    const sources = { original: before, claudeVersion: undefined, acceptedBaseline: undefined };
    const [markers, setMarkers] = createSignal<DiffMarkers | "failed" | null>(null);
    createEffect(() => {
      live();
      if (copied || map() === null) {
        setMarkers(null);
        return;
      }
      const version = model.getVersionId();
      void Promise.resolve(diffComputer.compute(model.uri.toString(), sources, model)).then(
        (calculation) => {
          if (model.isDisposed() || model.getVersionId() !== version) return;
          setMarkers(
            calculation.status === "ready" ? computeDiffMarkers(sources, calculation) : "failed",
          );
        },
      );
    });
    createEffect(() => {
      const painted = markers();
      if (painted === null || painted === "failed") diffPaint.clear();
      else diffPaint.paint(painted);
    });

    // Hidden lines and the marks: only the text, the folds or the questions change them. Returns the notes lost.
    const lost = createMemo(() => {
      map();
      const lineCount = model.getLineCount();
      const { first, last, folds } = shown();
      const hidden = folds
        .filter((fold) => !fold.open)
        .map(({ from, to }) => new monaco.Range(from, 1, to, 1));
      if (first > 1) hidden.push(new monaco.Range(1, 1, first - 1, 1));
      if (last < lineCount) hidden.push(new monaco.Range(last + 1, 1, lineCount, 1));
      const moreBand = (side: keyof MoreLines, beforeLine: number): CodeBand => ({
        beforeLine,
        label: MORE_LINES_LABEL,
        title: moreLinesTitle(side),
        open: () => options.showMore(side),
      });
      const bands = [
        ...(first > 1 ? [moreBand("above", 1)] : []),
        ...folds.map(
          ({ fold, open, from }): CodeBand => ({
            beforeLine: from,
            label: open
              ? `Hide · ${fold.label}`
              : `${fold.to - fold.from + 1} lines · ${fold.label}`,
            title: open ? "Hide These Lines" : "Show These Lines",
            open: () => options.toggleFold(fold.from),
          }),
        ),
        ...(last < lineCount ? [moreBand("below", last + 1)] : []),
      ];
      view.setHidden(hidden, bands);
      const marks: monaco.editor.IModelDeltaDecoration[] = [];
      // Marks `token` on live line `line`, when it holds it.
      const mark = (line: number | null, token: string, className: string): boolean => {
        const column = line === null ? -1 : model.getLineContent(line).indexOf(token);
        if (line !== null && column >= 0) {
          marks.push({
            range: new monaco.Range(line, column + 1, line, column + 1 + token.length),
            options: { inlineClassName: className },
          });
        }
        return column >= 0;
      };
      const lost = (code.notes ?? []).filter((note) => {
        const anchor = at(note.line);
        return !mark(anchor.exact ? anchor.afterLine : null, note.token, "walkthrough-mark");
      });
      for (const question of questions()) {
        mark(questionLine(question), question.quote, "walkthrough-asked");
      }
      decorations.set(marks);
      return lost.length;
    });
    createEffect(() => {
      const notices: (string | false)[] = [
        deleted && "Deleted since this walkthrough recorded it",
        tooLarge && "Too large to compare",
        markers() === "failed" && "Diff calculation failed",
        file.late === true && "Recorded after edits to this file began",
        afterText !== null && live() !== afterText && "Changed since this walkthrough was updated",
        lost() > 0 && "A noted line changed",
      ];
      options.onNotices(notices.filter((notice): notice is string => notice !== false));
    });

    const cards = createMemo((): ZoneCard<LineCard>[] => {
      map();
      const list: LineCard[] = [
        ...(code.notes ?? []).flatMap((note): LineCard[] =>
          at(note.line).exact
            ? [
                {
                  kind: "note",
                  key: `note:${note.line}:${note.token}`,
                  line: note.line,
                  text: note.text,
                  was: note.was ?? null,
                  indent: (copyLines[note.line - 1] ?? "").match(/^\s*/)![0].replace(/\t/g, "    ")
                    .length,
                },
              ]
            : [],
        ),
        ...questions().map((question): LineCard => ({ kind: "question", ...question })),
      ];
      return list.map((card) => ({
        key: card.key,
        afterLine: card.kind === "question" ? questionLine(card) : at(card.line).afterLine,
        data: card,
      }));
    });
    const removeCards = createZoneCards(editor, cards, (card) => <Card card={card()} />, {
      inset: 0,
      showInHiddenAreas: true,
      scrollOwner: "page",
    });

    // Asking is from a selection, once its gesture completes; the copy's line keeps the question in place.
    const unwatch = watchSelectionGestures(editor, options.actions, (selection, point) => {
      const quoted = selectionQuote(model, selection);
      if (map() === null || quoted === null) {
        options.actions.clear();
        return;
      }
      // The copy's line at or above the selection's last: a line added since names the recorded line above it.
      const toCopy = copied ? [] : diffLines(live(), copy);
      let last = quoted.range.endLineNumber;
      while (last > 1 && !mapLine(toCopy, last).exact) last--;
      const line = mapLine(toCopy, last).afterLine;
      options.onSelect(selectionExcerpt(model, selection).text, quoted.quote, line, point);
    });

    return {
      deleted,
      dispose: () => {
        settled.dispose();
        unwatch();
        removeCards();
        dispose();
        diffComputer.dispose();
        view.dispose();
      },
    };
  });
}

function Card(props: { card: LineCard }): JSX.Element {
  return (
    <Switch>
      <Match when={props.card.kind === "question" && props.card}>{(card) => card().render()}</Match>
      <Match when={props.card.kind === "note" && props.card}>
        {(note) => (
          <div class="walkthrough-note" style={{ "padding-left": `${note().indent}ch` }}>
            {note().text}
            <Show when={note().was}>
              <span class="walkthrough-was">Was: {note().was}</span>
            </Show>
          </div>
        )}
      </Match>
    </Switch>
  );
}
