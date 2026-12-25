import { createRoot, createSignal } from "solid-js";
import { describe, expect, it, vi } from "vitest";
import { createChapterNavigation } from "./review-chapter-navigation";
import type { ChapterGroup } from "./review-chapters";
import type { ReviewFileView } from "./review-store";

// Node resolves Solid's server build, whose effects never run.
vi.mock("solid-js", async () => await vi.importActual("solid-js/dist/solid.js"));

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
const mixed = () => [
  chapter(1, [file(true, false)]),
  chapter(2, [file(false, false)]),
  chapter(3, [file(true, true)]),
  chapter(4, [file(true, false)]),
];
const navigate = (kept: boolean, chapters: ChapterGroup<ReviewFileView>[]) => {
  const shown: number[] = [];
  const opened: ReviewFileView[] = [];
  const nav = createRoot(() =>
    createChapterNavigation({
      chapters: () => chapters,
      files: () => chapters.flatMap((group) => group.files),
      visibleFile: () => 2,
      keep: () => kept,
      open: (first) => shown.push(chapters.find((group) => group.files[0] === first)!.id),
      openFile: (file) => opened.push(file),
    }),
  );
  return { nav, shown, opened };
};

describe("createChapterNavigation", () => {
  it("steps from the named chapter, not the one being read", () => {
    const { nav, shown } = navigate(false, mixed());
    expect(nav.step(1, 1)).toBe(true);
    expect(nav.step(1, undefined)).toBe(true);
    expect(shown).toEqual([2, 4]);
  });

  it("moves on from a settled chapter, and not from one still loading or the last", () => {
    const { nav, shown, opened } = navigate(false, mixed());
    expect([nav.keep(1), nav.keep(2), nav.keep(4)]).toEqual([true, false, false]);
    expect([nav.follows(1), nav.follows(4)]).toEqual([true, false]);
    expect(shown).toEqual([2]);
    expect(opened).toEqual([]);
  });

  it("goes back from the last chapter once the host confirms it, past one kept just before", () => {
    const waiting = () => {
      const [pending, setPending] = createSignal(true);
      return { view: { loaded: () => true, pending } as unknown as ReviewFileView, setPending };
    };
    const [left, before, last] = [waiting(), waiting(), waiting()];
    const chapters = [chapter(1, [left.view]), chapter(2, [before.view]), chapter(3, [last.view])];
    const { nav, shown, opened } = navigate(true, chapters);
    expect([nav.keep(2), nav.keep(3), nav.finish(last.view)]).toEqual([true, true, true]);
    before.setPending(false);
    expect([shown, opened]).toEqual([[3], []]);
    last.setPending(false);
    expect(opened).toEqual([left.view]);
    expect(nav.finish(last.view)).toBe(true);
    expect(opened).toEqual([left.view, left.view]);
    left.setPending(false);
    expect(nav.finish(last.view)).toBe(false);
  });

  it("moves on after keeping a chapter's pending files", () => {
    const { nav, shown } = navigate(true, mixed());
    expect(nav.keep(undefined)).toBe(true);
    expect(shown).toEqual([4]);
  });

  it("opens the next chapter after the last file its own had left, whether or not the host has confirmed it", () => {
    const chapters = mixed();
    const { nav, shown } = navigate(false, chapters);
    expect(nav.finish(chapters[0]!.files[0]!)).toBe(true);
    expect(nav.finish(chapters[2]!.files[0]!)).toBe(true);
    expect(shown).toEqual([2, 4]);
  });

  it("stays while the chapter has another file left, and once nothing in the review is", () => {
    const [done, left] = [file(true, false), file(true, true)];
    const unfinished = [chapter(1, [done, left]), chapter(2, [file(true, true)])];
    expect(navigate(false, unfinished).nav.finish(done)).toBe(false);
    const finished = [chapter(1, [done]), chapter(2, [file(true, false)])];
    expect(navigate(false, finished).nav.finish(done)).toBe(false);
  });
});
