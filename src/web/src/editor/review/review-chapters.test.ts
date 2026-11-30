import { describe, expect, it } from "vitest";
import {
  applyChapters,
  type ChapterPlan,
  chaptersReady,
  groupReview,
  NO_CHAPTERS,
  newChapterBoard,
  type ReviewChaptersState,
  receiveChapters,
  shownOrder,
} from "./review-chapters";

const plan: ChapterPlan = {
  chapters: [
    { id: 1, title: "Base", brief: "First.", concepts: [], files: ["/w/b.ts"] },
    { id: 2, title: "Gone", brief: "", concepts: [], files: ["/w/gone.ts"] },
    {
      id: 3,
      title: "Uses it",
      brief: "",
      concepts: [
        { name: "base", what: "The base.", from: 1 },
        { name: "gone", what: "Left.", from: 2 },
        { name: "old", what: "Was there.", from: 0 },
      ],
      files: ["/w/c.ts", "/w/a.ts"],
    },
  ],
};
const state = (change: Partial<ReviewChaptersState>): ReviewChaptersState => ({
  ...NO_CHAPTERS,
  ...change,
});

describe("groupReview", () => {
  it("lists each chapter's listed files in the plan's order, numbering only chapters that show", () => {
    const groups = groupReview(["/w/a.ts", "/w/b.ts", "/w/c.ts"], (path) => path, plan);

    expect(groups.map((group) => [group.number, group.title, group.files])).toEqual([
      [1, "Base", ["/w/b.ts"]],
      [2, "Uses it", ["/w/c.ts", "/w/a.ts"]],
    ]);
    // A concept names the shown number of its chapter; one whose chapter shows nothing has no source.
    expect(groups[1]!.concepts.map((concept) => concept.from)).toEqual([1, 0, 0]);
  });

  it("puts files the plan has not placed last, in the order listed", () => {
    const groups = groupReview(["/w/z.ts", "/w/b.ts", "/w/d.ts"], (path) => path, plan);

    expect(groups.map((group) => [group.id, group.number, group.files])).toEqual([
      [1, 1, ["/w/b.ts"]],
      [0, 0, ["/w/z.ts", "/w/d.ts"]],
    ]);
  });
});

describe("chapter board", () => {
  it("shows a plan as soon as it arrives when the reader has not scrolled", () => {
    const board = newChapterBoard();
    receiveChapters(board, state({ order: "chapters", run: "making", startedAtMs: 1 }));
    expect(shownOrder(board)).toBe("files");

    receiveChapters(board, state({ order: "chapters", plan }));

    expect(shownOrder(board)).toBe("chapters");
    expect(chaptersReady(board)).toBe(false);
  });

  it("holds a plan made while the reader scrolled until they ask for it", () => {
    const board = newChapterBoard();
    receiveChapters(board, state({ order: "chapters", run: "making", startedAtMs: 1 }));
    board.scrolled = true;

    receiveChapters(board, state({ order: "chapters", plan }));
    expect([shownOrder(board), chaptersReady(board)]).toEqual(["files", true]);
    // A later message about the same plan does not slip it in.
    receiveChapters(board, state({ order: "chapters", plan: structuredClone(plan) }));
    expect(shownOrder(board)).toBe("files");

    applyChapters(board);
    expect([shownOrder(board), chaptersReady(board)]).toEqual(["chapters", false]);
  });

  it("applies a placement at once, and a plan a joining page is told of", () => {
    const board = newChapterBoard();
    board.scrolled = true;
    receiveChapters(board, state({ order: "chapter", plan }));
    expect(shownOrder(board)).toBe("chapter");

    const placed = {
      chapters: [...plan.chapters, { ...plan.chapters[0]!, id: 4, files: ["/w/d.ts"] }],
    };
    receiveChapters(board, state({ order: "chapter", run: "placing", startedAtMs: 2, plan }));
    receiveChapters(board, state({ order: "chapter", plan: placed }));
    expect(board.applied).toBe(board.state.plan);
    expect(board.applied!.chapters).toHaveLength(4);
  });

  it("goes back to files when the plan is gone", () => {
    const board = newChapterBoard();
    receiveChapters(board, state({ order: "chapters", plan }));

    receiveChapters(board, state({}));

    expect([shownOrder(board), board.applied]).toEqual(["files", null]);
  });
});
