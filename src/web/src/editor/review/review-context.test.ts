import { describe, expect, it, vi } from "vitest";

vi.mock("../monaco-setup", () => ({
  monaco: {
    Range: class {
      constructor(
        readonly startLineNumber: number,
        _startColumn: number,
        readonly endLineNumber: number,
      ) {}
    },
  },
}));
const { collapseReview, collapseUnchanged } = await import("./review-context");
const { FULL_CONTEXT } = await import("./review-store");

import type { DiffMarkers } from "./diff-markers";

// One changed line (50) in a 100-line file: lines 47–53 show, the rest collapses.
const markers = {
  hunks: [{ currentStart: 50, currentEndExclusive: 51 }],
  acceptedHunks: [],
} as unknown as DiffMarkers;
const lines = (revealed: Parameters<typeof collapseUnchanged>[2]) =>
  collapseUnchanged(markers, 100, revealed).map((range) => [
    range.startLineNumber,
    range.endLineNumber,
  ]);

describe("collapseUnchanged", () => {
  it("hides everything beyond the changes' context", () => {
    expect(lines([])).toEqual([
      [1, 46],
      [54, 100],
    ]);
  });

  it("shows revealed spans, merging them with adjacent context", () => {
    expect(lines([{ start: 20, end: 46 }])).toEqual([
      [1, 19],
      [54, 100],
    ]);
  });

  it("shows the whole file for the full-context span", () => {
    expect(lines([FULL_CONTEXT])).toEqual([]);
  });

  it("ignores a revealed span the file has shrunk past", () => {
    expect(lines([{ start: 150, end: 160 }])).toEqual([
      [1, 46],
      [54, 100],
    ]);
  });
});

describe("collapseReview", () => {
  // Line 50 changed (+1, and two lines deleted after line 51); tests at 40–60 (changed) and 70–80 (unchanged).
  const changed = {
    hunks: [
      { currentStart: 50, currentEndExclusive: 51, baselineStart: 50, baselineEndExclusive: 50 },
      { currentStart: 52, currentEndExclusive: 52, baselineStart: 52, baselineEndExclusive: 54 },
    ],
    acceptedHunks: [],
  } as unknown as DiffMarkers;
  const tests = (open: boolean) => [
    { name: "changed", start: 40, end: 60, open },
    { name: "unchanged", start: 70, end: 80, open: false },
  ];
  const spans = (ranges: { startLineNumber: number; endLineNumber: number }[]) =>
    ranges.map((range) => [range.startLineNumber, range.endLineNumber]);

  it("folds a changed test under its name line, with the changes it hides", () => {
    const collapse = collapseReview(changed, 100, [], tests(false));

    expect(collapse.folded).toEqual([
      { name: "changed", line: 40, body: { start: 41, end: 60 }, added: 1, removed: 2 },
    ]);
    expect(spans(collapse.context)).toEqual([
      [1, 39],
      [61, 100],
    ]);
    expect(collapse.opened).toEqual([]);
  });

  it("shows an opened test's changes under its name line", () => {
    const collapse = collapseReview(changed, 100, [], tests(true));

    expect(collapse.folded).toEqual([]);
    expect(collapse.opened).toEqual([{ name: "changed", line: 40 }]);
    expect(spans(collapse.context)).toEqual([
      [1, 39],
      [41, 46],
      [55, 100],
    ]);
  });

  it("folds an unchanged test once the reader reveals part of it, with no counts", () => {
    const collapse = collapseReview(changed, 100, [{ start: 75, end: 76 }], tests(false));

    expect(collapse.folded.map((test) => test.line)).toEqual([40, 70]);
    expect(collapse.folded[1]).toMatchObject({ added: 0, removed: 0 });
  });
});
