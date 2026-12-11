import { monaco } from "../monaco-setup";
import type { DiffMarkers } from "./diff-markers";
import type { LineSpan } from "./review-store";

// Unchanged lines kept either side of a change, matching the file-review reading distance.
export const CONTEXT_LINES = 3;

// A section reserves its height from its line counts until the real editor reports one, so the virtualizer's
// offsets don't collapse while models resolve. Nominal metrics — the editor overwrites them on first measure.
const NOMINAL_LINE_HEIGHT = 19;
const EDITOR_PADDING = 12;

/** The height a section's editor reserves before it mounts: its changed lines plus the context around them. */
export function estimatedEditorHeight(added: number, removed: number): number {
  return (added + removed + CONTEXT_LINES * 2) * NOMINAL_LINE_HEIGHT + EDITOR_PADDING;
}

/**
 * The stretches hidden because they lie more than `CONTEXT_LINES` from every change (bright or accepted) and
 * outside every `revealed` span. A failed diff (null markers) collapses nothing.
 */
export function collapseUnchanged(
  markers: DiffMarkers | null,
  lineCount: number,
  revealed: readonly LineSpan[],
): monaco.IRange[] {
  const spans = markers === null ? [] : changedSpans(markers);
  if (spans.length === 0) {
    return [];
  }
  // A pure deletion's span is empty (end < start) and its ghost hangs off the line above, so pad both edges.
  const padded = spans
    .map((span) => ({
      start: Math.max(1, Math.min(span.start, span.end + 1) - CONTEXT_LINES),
      end: Math.min(lineCount, Math.max(span.end, span.start - 1) + CONTEXT_LINES),
    }))
    .concat(
      revealed
        .filter((span) => span.start <= lineCount)
        .map((span) => ({ start: span.start, end: Math.min(lineCount, span.end) })),
    )
    .sort((a, b) => a.start - b.start);
  const shown: { start: number; end: number }[] = [];
  for (const span of padded) {
    const last = shown.at(-1);
    if (last !== undefined && span.start <= last.end + 1) {
      last.end = Math.max(last.end, span.end);
    } else {
      shown.push({ ...span });
    }
  }

  const hidden: monaco.IRange[] = [];
  let line = 1;
  for (const span of shown) {
    if (span.start > line) {
      hidden.push(new monaco.Range(line, 1, span.start - 1, 1));
    }
    line = span.end + 1;
  }
  if (line <= lineCount) {
    hidden.push(new monaco.Range(line, 1, lineCount, 1));
  }
  return hidden;
}

/** A test block of a reviewed file: its name, its first and last lines, and whether the reader opened it. */
export interface TestBlock {
  name: string;
  start: number;
  end: number;
  open: boolean;
}

/** A test on show: its name and name line. */
export interface ShownTest {
  name: string;
  line: number;
}

/** A collapsed test: its name line and hidden body, with the changed lines the body hides. */
export interface FoldedTest extends ShownTest {
  body: LineSpan;
  added: number;
  removed: number;
}

/** What a review file hides: unchanged stretches (each drawn as a band), collapsed tests, and opened tests' lines. */
export interface ReviewCollapse {
  context: monaco.IRange[];
  folded: FoldedTest[];
  opened: ShownTest[];
}

/**
 * The unchanged stretches `collapseUnchanged` hides, plus the body of every closed test that has a line on show.
 * Every shown test keeps its name line visible: a folded one with the counts of what it hides, an opened one with
 * the chevron that closes it.
 */
export function collapseReview(
  markers: DiffMarkers | null,
  lineCount: number,
  revealed: readonly LineSpan[],
  tests: readonly TestBlock[],
): ReviewCollapse {
  const plain = collapseUnchanged(markers, lineCount, revealed);
  const shown = tests.filter(
    (test) =>
      test.end > test.start &&
      !plain.some(
        (range) => range.startLineNumber <= test.start + 1 && test.end <= range.endLineNumber,
      ),
  );
  const hunks = markers?.hunks ?? [];
  const folded = shown
    .filter((test) => !test.open)
    .map((test): FoldedTest => {
      const body = { start: test.start + 1, end: test.end };
      const inside = (line: number): boolean => body.start <= line && line <= body.end;
      let added = 0;
      let removed = 0;
      for (const hunk of hunks) {
        for (let line = hunk.currentStart; line < hunk.currentEndExclusive; line++) {
          if (inside(line)) added++;
        }
        // A pure deletion's ghost hangs off the line above it.
        const at =
          hunk.currentEndExclusive > hunk.currentStart ? hunk.currentStart : hunk.currentStart - 1;
        if (inside(at)) removed += hunk.baselineEndExclusive - hunk.baselineStart;
      }
      return { name: test.name, line: test.start, body, added, removed };
    });
  const names = shown.map((test) => ({ start: test.start, end: test.start }));
  const context = collapseUnchanged(markers, lineCount, [...revealed, ...names]).flatMap((range) =>
    folded.reduce(
      (pieces, test) =>
        pieces.flatMap((piece) => [
          ...(piece.startLineNumber < test.body.start
            ? [
                new monaco.Range(
                  piece.startLineNumber,
                  1,
                  Math.min(piece.endLineNumber, test.body.start - 1),
                  1,
                ),
              ]
            : []),
          ...(piece.endLineNumber > test.body.end
            ? [
                new monaco.Range(
                  Math.max(piece.startLineNumber, test.body.end + 1),
                  1,
                  piece.endLineNumber,
                  1,
                ),
              ]
            : []),
        ]),
      [range],
    ),
  );
  return {
    context,
    folded,
    opened: shown
      .filter((test) => test.open)
      .map((test) => ({ name: test.name, line: test.start })),
  };
}

// Every changed line range in live-model coordinates: the bright pending hunks plus the faded accepted ones.
function changedSpans(markers: DiffMarkers): { start: number; end: number }[] {
  return [
    ...markers.hunks.map((hunk) => ({
      start: hunk.currentStart,
      end: hunk.currentEndExclusive - 1,
    })),
    ...markers.acceptedHunks.map((hunk) => ({
      start: hunk.anchorLine,
      end: hunk.anchorLine + (hunk.reviewEndExclusive - hunk.reviewStart) - 1,
    })),
  ];
}
