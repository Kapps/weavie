import { createSignal } from "solid-js";
import { describe, expect, it, vi } from "vitest";
import type { TestHit } from "../../tests/test-symbols";
import type { ReviewTest } from "./review-store";

const symbols = vi.hoisted(() => ({ found: Promise.withResolvers<unknown[]>() }));
vi.mock("../monaco-setup", () => ({
  monaco: {
    editor: {
      EditorOption: { lineDecorationsWidth: 0 },
      TrackedRangeStickiness: { NeverGrowsWhenTypingAtEdges: 1 },
      InjectedTextCursorStops: { None: 0 },
    },
    Range: class {},
  },
}));
vi.mock("../../tests/test-symbols", () => ({
  documentTestHits: () => symbols.found.promise,
  smallestTests: (hits: unknown[]) => hits,
  onDocumentSymbolProvidersChanged: () => () => {},
}));
vi.mock("../../editor-options", () => ({
  currentEditorOptions: () => ({ reviewCollapseTests: true }),
  onEditorOptionsChanged: () => () => {},
}));
const { createReviewTests } = await import("./review-tests");
const { collapseReview } = await import("./review-context");

const lines = { startLineNumber: 10, startColumn: 1, endLineNumber: 20, endColumn: 1 };
const multiplies: TestHit = { name: "multiplies", range: lines, fullRange: lines };

// A file remounted with the tests the review kept, laid out before the language server returns its symbols.
async function remount(kept: ReviewTest) {
  symbols.found = Promise.withResolvers();
  const [tests, setTests] = createSignal<readonly ReviewTest[]>([kept]);
  const collection = () => {
    let ranges: { range: unknown }[] = [];
    return {
      set: (next: { range: unknown }[]) => (ranges = next),
      clear: () => (ranges = []),
      getRange: (index: number) => ranges[index]?.range ?? null,
    };
  };
  const editor = {
    createDecorationsCollection: collection,
    getOption: () => 10,
    updateOptions: () => {},
  };
  const model = { getVersionId: () => 1, getLineMaxColumn: () => 1 };
  const layout = () => review.draw(collapseReview(null, 30, [], review.current()));
  const review = createReviewTests({
    editor: editor as never,
    model: model as never,
    rule: () => ({}) as never,
    tests,
    setTests,
    pointed: () => [12],
    onChange: layout,
  });
  const settled = () => new Promise((resolve) => setTimeout(resolve));
  layout();
  await settled();
  symbols.found.resolve([multiplies]);
  await settled();
  return tests();
}

describe("createReviewTests", () => {
  it("keeps a test a hint opened open across a remount", async () => {
    expect(await remount({ name: "multiplies", open: true, pointed: true })).toEqual([
      { name: "multiplies", open: true, pointed: true },
    ]);
  });

  it("keeps a pointed test the reader closed closed across a remount", async () => {
    expect(await remount({ name: "multiplies", open: false, pointed: true })).toEqual([
      { name: "multiplies", open: false, pointed: true },
    ]);
  });
});
