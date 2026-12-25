import { normalizePath } from "../fs-path";
import type { ReviewFileView } from "./review-store";

/** How a review's files are ordered. See docs/specs/review-chapters.md. */
export type ReviewOrder = "files" | "chapters" | "chapter";

export interface ChapterConcept {
  id: string;
  name: string;
  what: string;
  /** The id of the chapter that introduces it, or 0. */
  from: number;
}

export interface PlannedChapter {
  id: number;
  title: string;
  brief: string;
  concepts: ChapterConcept[];
  /** Absolute paths in reading order. */
  files: string[];
}

export interface ChapterPlan {
  chapters: PlannedChapter[];
}

/** A review's order, what its plan is doing, and the plan, as the host publishes them. */
export interface ReviewChaptersState {
  order: ReviewOrder;
  run: "idle" | "making" | "placing";
  startedAtMs: number;
  failure: string;
  plan: ChapterPlan | null;
}

export const NO_CHAPTERS: ReviewChaptersState = {
  order: "files",
  run: "idle",
  startedAtMs: 0,
  failure: "",
  plan: null,
};

/** One chapter as the review shows it: only its listed files, numbered among the chapters that have any. */
export interface ChapterGroup<T> {
  /** The plan's chapter id; 0 for the files the plan has not placed. */
  id: number;
  /** 1-based among the shown chapters; 0 for the unplaced group. */
  number: number;
  title: string;
  brief: string;
  /** `from` is the shown number of the chapter that introduces the concept, or 0. */
  concepts: ChapterConcept[];
  files: T[];
}

/** Whether a file is loaded with nothing left to review. */
export const reviewed = (file: ReviewFileView): boolean => file.loaded() && !file.pending();

/** How many of a chapter's files have nothing left to review. */
export const chapterReviewed = (chapter: ChapterGroup<ReviewFileView>): number =>
  chapter.files.filter(reviewed).length;

/** Whether every file of a chapter is loaded with nothing left to review. */
export const chapterSettled = (chapter: ChapterGroup<ReviewFileView>): boolean =>
  chapter.files.every(reviewed);

/**
 * Groups `listed` by `plan`: each chapter that holds a listed file, in the plan's order, then one group of the files
 * the plan has not placed, in the order listed.
 */
export function groupReview<T>(
  listed: readonly T[],
  pathOf: (file: T) => string,
  plan: ChapterPlan,
): ChapterGroup<T>[] {
  const byPath = new Map(listed.map((file) => [normalizePath(pathOf(file)), file]));
  const placed = new Set<T>();
  const shown = plan.chapters
    .map((chapter) => ({
      chapter,
      files: chapter.files.flatMap((path) => {
        const file = byPath.get(normalizePath(path));
        if (file === undefined || placed.has(file)) return [];
        placed.add(file);
        return [file];
      }),
    }))
    .filter((group) => group.files.length > 0);
  const numberOf = new Map(shown.map((group, index) => [group.chapter.id, index + 1]));
  const groups = shown.map(
    ({ chapter, files }, index): ChapterGroup<T> => ({
      id: chapter.id,
      number: index + 1,
      title: chapter.title,
      brief: chapter.brief,
      concepts: chapter.concepts.map((concept) => ({
        ...concept,
        from: numberOf.get(concept.from) ?? 0,
      })),
      files,
    }),
  );
  const unplaced = listed.filter((file) => !placed.has(file));
  return unplaced.length === 0
    ? groups
    : [
        ...groups,
        { id: 0, number: 0, title: "New Files", brief: "", concepts: [], files: unplaced },
      ];
}

/** One session's chapters on the page: what the host says, and the plan whose order the review shows. */
export interface ChapterBoard {
  state: ReviewChaptersState;
  planKey: string;
  /** The plan the review is ordered by; a newer one waits while the reader is mid-scroll. */
  applied: ChapterPlan | null;
  appliedKey: string;
  /** Whether the reader scrolled since the plan being made was asked for. */
  scrolled: boolean;
  /** Whether a plan is waiting for the reader to ask for it. */
  held: boolean;
  /** The id of the chapter on screen in One Chapter order. */
  shown: number;
  /** The last grouping, reused while the plan and the listed files stand, so its headings are not rebuilt. */
  grouped: { key: string; chapters: ChapterGroup<unknown>[] } | null;
}

export const newChapterBoard = (): ChapterBoard => ({
  state: NO_CHAPTERS,
  planKey: "",
  applied: null,
  appliedKey: "",
  scrolled: false,
  held: false,
  shown: 0,
  grouped: null,
});

/** Takes the host's state. A plan that finishes being made after the reader scrolled is held, not applied. */
export function receiveChapters(board: ChapterBoard, incoming: ReviewChaptersState): void {
  const key = incoming.plan === null ? "" : JSON.stringify(incoming.plan);
  const made = board.state.run === "making" && incoming.run !== "making";
  if (incoming.run === "making" && board.state.run !== "making") board.scrolled = false;
  board.state = { ...incoming, plan: key === board.planKey ? board.state.plan : incoming.plan };
  board.planKey = key;
  if (key === board.appliedKey) board.held = false;
  else if (incoming.plan !== null && (board.held || (made && board.scrolled))) board.held = true;
  else applyChapters(board);
}

/** Orders the review by the host's latest plan. */
export function applyChapters(board: ChapterBoard): void {
  board.applied = board.state.plan;
  board.appliedKey = board.planKey;
  board.held = false;
}

/** Whether a plan is waiting to be shown. */
export const chaptersReady = (board: ChapterBoard): boolean => board.held;

/** The order the review is in: the host's, once a plan is applied. */
export const shownOrder = (board: ChapterBoard): ReviewOrder =>
  board.applied === null ? "files" : board.state.order;

/** A review's files in its order, its chapters, and the files on screen: one chapter's in One Chapter order. */
export interface Arrangement<T> {
  files: T[];
  chapters: ChapterGroup<T>[];
  shown: T[];
}

/**
 * Arranges `items` (listed by path, at `paths`) by the board's applied plan. In One Chapter order the chapter on
 * screen is the board's, else the first with an `unsettled` file.
 */
export function arrangeReview<T>(
  board: ChapterBoard,
  items: readonly T[],
  paths: readonly string[],
  unsettled: (item: T) => boolean,
): Arrangement<T> {
  const order = shownOrder(board);
  if (board.applied === null || order === "files") {
    board.grouped = null;
    return { files: [...items], chapters: [], shown: [...items] };
  }
  const key = `${board.appliedKey}\0${paths.join("\0")}`;
  if (board.grouped?.key !== key) {
    const pathOf = new Map(items.map((item, index) => [item, paths[index]!]));
    board.grouped = {
      key,
      chapters: groupReview(items, (item) => pathOf.get(item)!, board.applied),
    };
  }
  const chapters = board.grouped.chapters as ChapterGroup<T>[];
  const files = chapters.flatMap((group) => group.files);
  if (order !== "chapter") return { files, chapters, shown: files };
  const shown =
    chapters.find((group) => group.id === board.shown) ??
    chapters.find((group) => group.files.some(unsettled)) ??
    chapters[0];
  board.shown = shown?.id ?? 0;
  return { files, chapters, shown: shown?.files ?? [] };
}
