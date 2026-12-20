import { createRoot } from "solid-js";
import { describe, expect, it } from "vitest";
import { createChapterNavigation } from "./review-chapter-navigation";
import type { ChapterGroup } from "./review-chapters";
import type { ReviewFileView } from "./review-store";

const file = (loaded: boolean, pending: boolean) =>
  ({ loaded: () => loaded, pending: () => pending }) as unknown as ReviewFileView;
const chapter = (id: number, files: ReviewFileView[]): ChapterGroup<ReviewFileView> => ({
  id,
  number: id,
  title: `${id}`,
  brief: "",
  concepts: [],
  files,
});

// 1 is settled, 2 is still loading, 3 has a pending file and is the one being read, 4 is settled and last.
const navigate = (kept: boolean) => {
  const chapters = [
    chapter(1, [file(true, false)]),
    chapter(2, [file(false, false)]),
    chapter(3, [file(true, true)]),
    chapter(4, [file(true, false)]),
  ];
  const shown: number[] = [];
  const nav = createRoot(() =>
    createChapterNavigation({
      chapters: () => chapters,
      files: () => chapters.flatMap((group) => group.files),
      visibleFile: () => 2,
      show: (id) => shown.push(id),
      keep: () => kept,
      revealTop: () => {},
    }),
  );
  return { nav, shown };
};

describe("createChapterNavigation", () => {
  it("steps from the named chapter, not the one being read", () => {
    const { nav, shown } = navigate(false);
    expect(nav.step(1, 1)).toBe(true);
    expect(nav.step(1, undefined)).toBe(true);
    expect(shown).toEqual([2, 4]);
  });

  it("moves on from a settled chapter, and not from one still loading or the last", () => {
    const { nav, shown } = navigate(false);
    expect([nav.keep(1), nav.keep(2), nav.keep(4)]).toEqual([true, false, false]);
    expect([nav.follows(1), nav.follows(4)]).toEqual([true, false]);
    expect(shown).toEqual([2]);
  });

  it("moves on after keeping a chapter's pending files", () => {
    const { nav, shown } = navigate(true);
    expect(nav.keep(undefined)).toBe(true);
    expect(shown).toEqual([4]);
  });
});
