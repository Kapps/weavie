import { normalizePath } from "../fs-path";

/** How a review's files are ordered. See docs/specs/review-chapters.md. */
export type ReviewOrder = "files" | "chapters" | "chapter";

export interface ChapterConcept {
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
}

export const newChapterBoard = (): ChapterBoard => ({
  state: NO_CHAPTERS,
  planKey: "",
  applied: null,
  appliedKey: "",
  scrolled: false,
  held: false,
  shown: 0,
});

/** Takes the host's state. A plan that finishes being made after the reader scrolled is held, not applied. */
export function receiveChapters(board: ChapterBoard, incoming: ReviewChaptersState): void {
  const key = incoming.plan === null ? "" : JSON.stringify(incoming.plan);
  const made = board.state.run === "making" && incoming.run !== "making";
  if (incoming.run === "making" && board.state.run !== "making") board.scrolled = false;
  board.state = { ...incoming, plan: key === board.planKey ? board.state.plan : incoming.plan };
  board.planKey = key;
  if (incoming.plan !== null && (board.held || (made && board.scrolled))) board.held = true;
  else if (key !== board.appliedKey) applyChapters(board);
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
