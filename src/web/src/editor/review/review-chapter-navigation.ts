import { type Accessor, createEffect, createMemo, createSignal, untrack } from "solid-js";
import { type ChapterGroup, chapterSettled, reviewed } from "./review-chapters";
import type { ReviewFileView } from "./review-store";

export interface ChapterNavigation {
  /** The chapter being read: the one holding the file on screen. */
  current: Accessor<ChapterGroup<ReviewFileView> | undefined>;
  /** Brings a chapter's heading to the top; false when the review has no such chapter. */
  reveal(id: number): boolean;
  revealNumber(number: number): boolean;
  /** Whether another chapter follows chapter `id`. */
  follows(id: number): boolean;
  /** Moves from chapter `id`, or the one being read, to the next or previous chapter's heading. */
  step(delta: 1 | -1, id: number | undefined): boolean;
  /** Keeps chapter `id`, or the one being read, then moves on from it; a settled chapter just moves to the next. */
  keep(id: number | undefined): boolean;
  /** Moves on from the chapter `file` finishes; false while that chapter, or nothing in the review, has more. */
  finish(file: ReviewFileView): boolean;
}

/** Moving between a review's chapters, over the files on screen. */
export function createChapterNavigation(deps: {
  chapters: Accessor<ChapterGroup<ReviewFileView>[]>;
  files: Accessor<ReviewFileView[]>;
  visibleFile: Accessor<number | undefined>;
  /** Keeps a chapter's pending files; false when it has none. */
  keep(id: number): boolean;
  /** Brings the heading above a chapter's first file to the top. */
  open(first: ReviewFileView): void;
  openFile(file: ReviewFileView): void;
}): ChapterNavigation {
  const holding = (file: ReviewFileView) =>
    deps.chapters().find((chapter) => chapter.files.includes(file));
  const current = createMemo(() => {
    const file = deps.files()[deps.visibleFile() ?? 0];
    return file === undefined ? undefined : holding(file);
  });
  const reveal = (id: number): boolean => {
    const chapter = deps.chapters().find((candidate) => candidate.id === id);
    if (chapter === undefined) return false;
    deps.open(chapter.files[0]!);
    return true;
  };
  const indexOf = (id: number | undefined): number =>
    id === undefined
      ? deps.chapters().indexOf(current()!)
      : deps.chapters().findIndex((candidate) => candidate.id === id);
  const beside = (id: number | undefined, delta: 1 | -1) => {
    const at = indexOf(id);
    return at < 0 ? undefined : deps.chapters()[at + delta];
  };
  // The last chapter has none to move on to, so finishing it goes back to the first file still left. That waits for
  // the host to confirm the keep: until then, a chapter kept just before would look unfinished.
  const goBack = (): boolean => {
    const left = deps
      .chapters()
      .flatMap((chapter) => chapter.files)
      .find((file) => !reviewed(file));
    if (left !== undefined) deps.openFile(left);
    return left !== undefined;
  };
  const [closing, setClosing] = createSignal<number>();
  createEffect(() => {
    const chapter = deps.chapters().find((candidate) => candidate.id === closing());
    if (chapter === undefined || !chapterSettled(chapter)) return;
    setClosing(undefined);
    untrack(() => current()?.id === chapter.id && goBack());
  });
  return {
    current,
    reveal,
    revealNumber: (number) =>
      reveal(deps.chapters().find((candidate) => candidate.number === number)?.id ?? -1),
    follows: (id) => beside(id, 1) !== undefined,
    step: (delta, id) => {
      const to = beside(id, delta);
      return to !== undefined && reveal(to.id);
    },
    keep: (id) => {
      const chapter = deps.chapters()[indexOf(id)];
      if (chapter === undefined) return false;
      const kept = deps.keep(chapter.id);
      const next = beside(chapter.id, 1);
      if (next !== undefined) return (kept || chapterSettled(chapter)) && reveal(next.id);
      if (kept) setClosing(chapter.id);
      return kept;
    },
    finish: (file) => {
      const left = (chapter: ChapterGroup<ReviewFileView>): boolean =>
        chapter.files.some((other) => other !== file && !reviewed(other));
      const chapter = holding(file);
      if (chapter === undefined || left(chapter) || !deps.chapters().some(left)) return false;
      const next = beside(chapter.id, 1);
      if (next !== undefined) return reveal(next.id);
      return !reviewed(file) || goBack();
    },
  };
}
