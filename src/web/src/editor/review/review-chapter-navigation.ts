import { type Accessor, createMemo } from "solid-js";
import { chapterSettled } from "./ReviewChapterHeading";
import type { ChapterGroup } from "./review-chapters";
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
  /** Keeps chapter `id`, or the one being read, then moves to the next; a settled chapter just moves. */
  keep(id: number | undefined): boolean;
}

/** Moving between a review's chapters, over the files on screen. */
export function createChapterNavigation(deps: {
  chapters: Accessor<ChapterGroup<ReviewFileView>[]>;
  files: Accessor<ReviewFileView[]>;
  visibleFile: Accessor<number | undefined>;
  /** Puts a chapter on screen in One Chapter order. */
  show(id: number): void;
  /** Keeps a chapter's pending files; false when it has none. */
  keep(id: number): boolean;
  revealTop(index: number): void;
}): ChapterNavigation {
  const current = createMemo(() => {
    const file = deps.files()[deps.visibleFile() ?? 0];
    return file === undefined
      ? undefined
      : deps.chapters().find((chapter) => chapter.files.includes(file));
  });
  const reveal = (id: number): boolean => {
    const chapter = deps.chapters().find((candidate) => candidate.id === id);
    if (chapter === undefined) return false;
    deps.show(id);
    const index = deps.files().indexOf(chapter.files[0]!);
    if (index < 0) return false;
    deps.revealTop(index);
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
      const next = beside(chapter.id, 1);
      const kept = deps.keep(chapter.id);
      const onward = next !== undefined && (kept || chapterSettled(chapter));
      if (onward) reveal(next.id);
      return kept || onward;
    },
  };
}
