import { type Accessor, batch, createSignal, type Signal, untrack } from "solid-js";
import type { ClientSession } from "../../bridge";
import { setContext } from "../../commands/context";
import { normalizePath } from "../fs-path";
import type { ReviewResume } from "../session-types";
import {
  applyChapters,
  arrangeReview,
  type ChapterBoard,
  type ChapterGroup,
  chaptersReady,
  newChapterBoard,
  type ReviewChaptersState,
  type ReviewOrder,
  receiveChapters,
  shownOrder,
} from "./review-chapters";

/** One changed file in a review, including aggregate counts and its first changed line. */
export interface ReviewFile {
  path: string;
  name: string;
  added: number;
  removed: number;
  /** Changed lines not yet kept; reverted changes leave the diff, so they shrink `added + removed` instead. */
  pendingLines: number;
  line: number;
  currentExists: boolean;
}

/**
 * The revisions of the three authoritative text boundaries, null where that version of the file doesn't exist, so
 * one comparison covers content and existence. Baseline texts resolve through review-texts.
 */
export interface ReviewFileDiff {
  rejected: { text: string; stale: boolean }[];
  path: string;
  name: string;
  acceptedBaselineRevision: string | null;
  baselineRevision: string | null;
  /** The current text's revision. */
  revision: string | null;
}

/** How the view showing a file's diff moves on to the review's other files. */
export interface ReviewWalk {
  reveal(file: ReviewFile, line: number): void;
  /** The file's last pending change was just kept or reverted, before the host has said so. */
  finished(): void;
}

/** What a git review compares with: the ref, and the commit its files are listed from. */
export interface ReviewBase {
  target: string;
  commit: string;
}

/** One change to a review: its file list, and the diffs of the files the change touched. */
export interface ReviewChange {
  label: string;
  /** Null for an agent's own edits. */
  base: ReviewBase | null;
  files: ReviewFile[];
  diffs: ReviewFileDiff[];
}

/** A 1-based inclusive line range of a file's live model. */
export interface LineSpan {
  start: number;
  end: number;
}

/** A test on show in a reviewed test file, by its name (numbered when repeated), and whether it is open. */
export interface ReviewTest {
  name: string;
  open: boolean;
  /** A hint or comment points into it, so it has already opened for one and stays as the reader left it. */
  pointed: boolean;
}

/** The revealed span that shows every unchanged line, however long the file grows. */
export const FULL_CONTEXT: LineSpan = { start: 1, end: Number.POSITIVE_INFINITY };

export const isFullContext = (spans: readonly LineSpan[]): boolean =>
  spans.some((span) => span.start <= 1 && span.end === Number.POSITIVE_INFINITY);

export interface ReviewHistory {
  canUndo: boolean;
  canUndoKeep: boolean;
  canUndoRevert: boolean;
  canRedo: boolean;
}

export const EMPTY_REVIEW_HISTORY: ReviewHistory = {
  canUndo: false,
  canUndoKeep: false,
  canUndoRevert: false,
  canRedo: false,
};

/** Stable per-file projection. A diff/comment push updates only its matching accessors. */
export interface ReviewFileView {
  summary: Accessor<ReviewFile>;
  diff: Accessor<ReviewFileDiff | null>;
  collapsed: Accessor<boolean>;
  /** Unchanged lines the user expanded; everything else beyond the changes' context stays collapsed. */
  context: Accessor<readonly LineSpan[]>;
  /** The file's tests on show, each closed until the reader opens it; empty for a file with none. */
  tests: Accessor<readonly ReviewTest[]>;
  /** Whether the host has pushed this file's diff yet — a fully reviewed file has no diff but is loaded. */
  loaded: Accessor<boolean>;
  /** Whether anything in this file still needs review. The authoritative answer; never re-derive it. */
  pending: Accessor<boolean>;
}

export interface ReviewOverview {
  history: ReviewHistory;
  label: string;
  base: ReviewBase | null;
  /** The session overview's sections collapsed in this session (used when collapse is remembered per session). */
  collapsedSections: readonly string[];
  /** Every file of the review, in its order. */
  files: ReviewFileView[];
  /** The files on screen: all of them, or one chapter's in One Chapter order. */
  shown: ReviewFileView[];
  added: number;
  removed: number;
  fullyLoaded: Accessor<boolean>;
  hasPending: Accessor<boolean>;
  /** The order the review is in. */
  order: ReviewOrder;
  /** The review's chapters, empty in Files order. */
  chapters: ChapterGroup<ReviewFileView>[];
  /** The id of the chapter on screen in One Chapter order. */
  shownChapter: number;
  plan: ReviewPlanStatus;
}

/** What the chapter plan is doing, beside the order switch. */
export interface ReviewPlanStatus {
  /** The order the host holds, which the review moves to once a plan is applied. */
  asked: ReviewOrder;
  run: ReviewChaptersState["run"];
  startedAtMs: number;
  failure: string;
  /** A plan arrived while the reader was scrolling and waits to be shown. */
  ready: boolean;
}

interface ReviewEntry {
  summary: ReviewFile | null;
  diff: ReviewFileDiff | null;
  pending: boolean | null;
  collapsed: boolean;
  context: Signal<readonly LineSpan[]>;
  tests: Signal<readonly ReviewTest[]>;
  /** This file's last pushed state, so "reviewed" can be pinned to the exact thing the user reviewed. */
  signature: string;
  /** The signature the file was marked reviewed at; null while it still needs review. */
  reviewedAt: string | null;
  view: ReviewFileView | null;
  touch: (() => void) | null;
}

/** Identifies exactly what a file presents for review: its content, its existence, and whether it's pending. */
function reviewSignature(diff: ReviewFileDiff, pending: boolean): string {
  return `${pending ? "1" : "0"}\0${diff.revision ?? ""}`;
}

export interface SessionReviewBoard {
  files: ReviewFileView[];
  shown: ReviewFileView[];
  chapters: ChapterGroup<ReviewFileView>[];
  label: string;
  base: ReviewBase | null;
  collapsedSections: readonly string[];
  added: number;
  removed: number;
  history: ReviewHistory;
}

interface MutableReviewBoard extends SessionReviewBoard {
  entries: Map<string, ReviewEntry>;
  /** The review's files as the host lists them, by path. */
  listed: ReviewFile[];
  /** Each file's index in `files`, by normalized path. */
  positions: Map<string, number>;
  chapterBoard: ChapterBoard;
  revision: Accessor<number>;
  touch(): void;
}

export function canCloseReview(state: { files: readonly unknown[]; label: string }): boolean {
  return state.files.length > 0 || state.label.length > 0;
}

export interface ReviewStore {
  overview: Accessor<ReviewOverview>;
  overviewFor(session: ClientSession): ReviewOverview;
  count: Accessor<number>;
  board(session: ClientSession): SessionReviewBoard;
  restore(session: ClientSession, resume: ReviewResume): void;
  select(session: ClientSession | null): void;
  /** Applies one review change as one notification and one save. */
  apply(session: ClientSession, change: ReviewChange): SessionReviewBoard;
  /** The index of `path` in the board's files, or -1. */
  position(session: ClientSession, path: string): number;
  /** Takes the host's order, plan and plan status. */
  setChapters(session: ClientSession, chapters: ReviewChaptersState): SessionReviewBoard;
  /** Shows a plan that was waiting for the reader. */
  showReadyChapters(session: ClientSession): void;
  /** The reader scrolled; a plan still being made will wait for them. */
  noteScroll(session: ClientSession): void;
  /** Puts the chapter holding `path`, or chapter `id`, on screen in One Chapter order. */
  showChapter(session: ClientSession, target: { id: number } | { path: string }): void;
  /** The diff last pushed for `path`, or null when the file shows no review. */
  diffFor(session: ClientSession, path: string): ReviewFileDiff | null;
  setHistory(session: ClientSession, history: ReviewHistory): SessionReviewBoard;
  setFileCollapsed(session: ClientSession, path: string, collapsed: boolean): SessionReviewBoard;
  setFileContext(session: ClientSession, path: string, context: readonly LineSpan[]): void;
  setFileTests(session: ClientSession, path: string, tests: readonly ReviewTest[]): void;
  setSectionCollapsed(session: ClientSession, section: string, collapsed: boolean): void;
  reset(session: ClientSession): SessionReviewBoard;
}

const emptyOverview = (): ReviewOverview => ({
  history: EMPTY_REVIEW_HISTORY,
  label: "",
  base: null,
  collapsedSections: [],
  files: [],
  shown: [],
  added: 0,
  removed: 0,
  fullyLoaded: () => true,
  hasPending: () => false,
  order: "files",
  chapters: [],
  shownChapter: 0,
  plan: { asked: "files", run: "idle", startedAtMs: 0, failure: "", ready: false },
});

/** Owns the authoritative web mirror of each session's review board and its selected projection. */
export function createReviewStore(
  persist: (session: ClientSession, resume: ReviewResume) => void,
): ReviewStore {
  const boards = new WeakMap<ClientSession, MutableReviewBoard>();
  const [overview, setOverview] = createSignal<ReviewOverview>(emptyOverview());
  const [count, setCount] = createSignal(0);
  let selected: ClientSession | null = null;

  const board = (session: ClientSession): MutableReviewBoard => {
    const existing = boards.get(session);
    if (existing !== undefined) {
      return existing;
    }
    const [revision, setRevision] = createSignal(0);
    const created: MutableReviewBoard = {
      revision,
      touch: () => setRevision((value) => value + 1),
      entries: new Map(),
      listed: [],
      positions: new Map(),
      chapterBoard: newChapterBoard(),
      files: [],
      shown: [],
      chapters: [],
      label: "",
      base: null,
      collapsedSections: [],
      added: 0,
      removed: 0,
      history: EMPTY_REVIEW_HISTORY,
    };
    boards.set(session, created);
    return created;
  };

  const overviewFor = (session: ClientSession): ReviewOverview => {
    const state = board(session);
    state.revision();
    return {
      history: state.history,
      label: state.label,
      base: state.base,
      collapsedSections: state.collapsedSections,
      files: state.files,
      shown: state.shown,
      added: state.added,
      removed: state.removed,
      fullyLoaded: () => state.files.every((file) => file.loaded()),
      hasPending: () => state.files.some((file) => file.pending()),
      order: shownOrder(state.chapterBoard),
      chapters: state.chapters,
      shownChapter: state.chapterBoard.shown,
      plan: {
        asked: state.chapterBoard.state.order,
        run: state.chapterBoard.state.run,
        startedAtMs: state.chapterBoard.state.startedAtMs,
        failure: state.chapterBoard.state.failure,
        ready: chaptersReady(state.chapterBoard),
      },
    };
  };
  const publish = (session: ClientSession, state: MutableReviewBoard): void => {
    state.touch();
    if (selected !== session) return;
    setCount(state.files.length);
    setOverview(overviewFor(session));
    setContext("reviewClosable", canCloseReview(state));
    setContext("reviewSetActive", state.files.length > 0);
    setContext("reviewChaptersAvailable", state.label !== "" && state.files.length > 0);
    setContext("reviewChaptersShown", shownOrder(state.chapterBoard) !== "files");
    setContext("reviewChaptersMaking", state.chapterBoard.state.run === "making");
  };

  // The one order every surface reads: the listed files by path, or by the applied plan's chapters.
  const arrange = (state: MutableReviewBoard): void => {
    const views = state.listed.map((file) =>
      attachView(ensureEntry(state, file.path, !file.currentExists), file),
    );
    const arranged = untrack(() =>
      arrangeReview(
        state.chapterBoard,
        views,
        state.listed.map((file) => file.path),
        (file) => !file.loaded() || file.pending(),
      ),
    );
    state.files = arranged.files;
    state.shown = arranged.shown;
    state.chapters = arranged.chapters;
    state.positions = new Map(
      untrack(() =>
        arranged.files.map((file, index) => [normalizePath(file.summary().path), index]),
      ),
    );
  };

  const save = (session: ClientSession, state: MutableReviewBoard): void => {
    persist(session, {
      files: Object.fromEntries(
        [...state.entries].map(([path, entry]) => [
          path,
          {
            collapsed: entry.collapsed,
            signature: entry.signature,
            reviewedAt: entry.reviewedAt,
          },
        ]),
      ),
      collapsedSections: [...state.collapsedSections],
    });
  };

  const ensureEntry = (
    state: MutableReviewBoard,
    path: string,
    collapsed: boolean,
  ): ReviewEntry => {
    const key = normalizePath(path);
    const existing = state.entries.get(key);
    if (existing !== undefined) {
      return existing;
    }
    const created: ReviewEntry = {
      summary: null,
      diff: null,
      pending: null,
      collapsed,
      context: createSignal<readonly LineSpan[]>([]),
      tests: createSignal<readonly ReviewTest[]>([]),
      signature: "",
      reviewedAt: null,
      view: null,
      touch: null,
    };
    state.entries.set(key, created);
    return created;
  };

  const attachView = (entry: ReviewEntry, summary: ReviewFile): ReviewFileView => {
    entry.summary = summary;
    if (entry.view !== null) {
      entry.touch?.();
      return entry.view;
    }
    const [revision, setRevision] = createSignal(0);
    entry.touch = () => setRevision((value) => value + 1);
    entry.view = {
      summary: () => {
        revision();
        return entry.summary!;
      },
      diff: () => {
        revision();
        return entry.diff;
      },
      collapsed: () => {
        revision();
        return entry.collapsed;
      },
      context: entry.context[0],
      tests: entry.tests[0],
      loaded: () => {
        revision();
        return entry.pending !== null;
      },
      pending: () => {
        revision();
        return entry.pending === true;
      },
    };
    return entry.view;
  };

  const restore = (session: ClientSession, resume: ReviewResume): void => {
    const state = board(session);
    for (const [path, saved] of Object.entries(resume.files)) {
      Object.assign(ensureEntry(state, path, saved.collapsed), saved);
    }
    state.collapsedSections = resume.collapsedSections ?? [];
    publish(session, state);
  };

  const apply = (
    session: ClientSession,
    { label, base, files, diffs }: ReviewChange,
  ): SessionReviewBoard => {
    const state = board(session);
    // One notification for the whole change, not one per file a reader of every file would rerun on.
    batch(() => {
      for (const diff of diffs) setDiff(state, diff);
      const live = new Set(files.map((file) => normalizePath(file.path)));
      for (const key of state.entries.keys()) {
        if (!live.has(key)) {
          state.entries.delete(key);
        }
      }
      state.listed = files;
      arrange(state);
      state.label = label;
      state.base = base;
      state.added = files.reduce((total, file) => total + file.added, 0);
      state.removed = files.reduce((total, file) => total + file.removed, 0);
      if (diffs.length > 0 || files.length === 0) save(session, state);
      publish(session, state);
    });
    return state;
  };
  const position = (session: ClientSession, path: string): number =>
    board(session).positions.get(normalizePath(path)) ?? -1;

  const rearrange = (
    session: ClientSession,
    change: (chapters: ChapterBoard) => void,
  ): MutableReviewBoard => {
    const state = board(session);
    batch(() => {
      change(state.chapterBoard);
      arrange(state);
      publish(session, state);
    });
    return state;
  };
  const setChapters = (session: ClientSession, chapters: ReviewChaptersState): SessionReviewBoard =>
    rearrange(session, (held) => receiveChapters(held, chapters));
  const showReadyChapters = (session: ClientSession): void =>
    void rearrange(session, applyChapters);
  const noteScroll = (session: ClientSession): void => {
    const chapters = board(session).chapterBoard;
    if (chapters.state.run === "making") chapters.scrolled = true;
  };
  const showChapter = (session: ClientSession, target: { id: number } | { path: string }): void => {
    const state = board(session);
    if (shownOrder(state.chapterBoard) !== "chapter") return;
    const id =
      "id" in target
        ? target.id
        : state.chapters.find((group) =>
            group.files.includes(state.files[position(session, target.path)]!),
          )?.id;
    if (id !== undefined && id !== state.chapterBoard.shown) {
      rearrange(session, (chapters) => {
        chapters.shown = id;
      });
    }
  };

  const setDiff = (state: MutableReviewBoard, diff: ReviewFileDiff): void => {
    const entry = ensureEntry(state, diff.path, diff.revision === null);
    const pending = isPending(diff);
    entry.diff = isFullyAccepted(diff) && diff.rejected.length === 0 ? null : diff;
    // "Reviewed" is a claim about one exact state: anything new in the file un-reviews it, because there is now
    // something the user hasn't seen. A file with nothing left pending is reviewed at whatever it now holds.
    const signature = reviewSignature(diff, pending);
    const moved = entry.signature !== signature;
    if (entry.reviewedAt !== null && entry.reviewedAt !== signature) {
      entry.collapsed = false;
      entry.reviewedAt = null;
    }
    entry.signature = signature;
    // Only the transition into "nothing left pending" folds a file away; a redundant re-push of the same state
    // must not undo a fold the user deliberately opened.
    if (!pending && moved) {
      entry.collapsed = true;
      entry.reviewedAt = signature;
    }
    entry.pending = pending;
    entry.touch?.();
  };

  const diffFor = (session: ClientSession, path: string): ReviewFileDiff | null =>
    board(session).entries.get(normalizePath(path))?.diff ?? null;

  const setHistory = (session: ClientSession, history: ReviewHistory): SessionReviewBoard => {
    const state = board(session);
    state.history = history;
    publish(session, state);
    return state;
  };

  const setFileCollapsed = (
    session: ClientSession,
    path: string,
    collapsed: boolean,
  ): SessionReviewBoard => {
    const state = board(session);
    const entry = state.entries.get(normalizePath(path));
    if (entry !== undefined && entry.collapsed !== collapsed) {
      entry.collapsed = collapsed;
      entry.reviewedAt = collapsed ? entry.signature : null;
      entry.touch?.();
    }
    save(session, state);
    return state;
  };
  const setFileContext = (
    session: ClientSession,
    path: string,
    context: readonly LineSpan[],
  ): void => {
    board(session).entries.get(normalizePath(path))?.context[1](context);
  };
  const setFileTests = (
    session: ClientSession,
    path: string,
    tests: readonly ReviewTest[],
  ): void => {
    board(session).entries.get(normalizePath(path))?.tests[1](tests);
  };
  const setSectionCollapsed = (
    session: ClientSession,
    section: string,
    collapsed: boolean,
  ): void => {
    const state = board(session);
    if (state.collapsedSections.includes(section) === collapsed) return;
    state.collapsedSections = collapsed
      ? [...state.collapsedSections, section]
      : state.collapsedSections.filter((id) => id !== section);
    save(session, state);
    publish(session, state);
  };
  const reset = (session: ClientSession): SessionReviewBoard => {
    const state = board(session);
    state.entries.clear();
    state.listed = [];
    state.positions = new Map();
    state.files = [];
    state.shown = [];
    state.chapters = [];
    state.label = "";
    state.base = null;
    state.added = 0;
    state.removed = 0;
    state.history = EMPTY_REVIEW_HISTORY;
    publish(session, state);
    return state;
  };

  const select = (session: ClientSession | null): void => {
    selected = session;
    if (session === null) {
      setOverview(emptyOverview());
      setCount(0);
      setContext("reviewClosable", false);
      setContext("reviewSetActive", false);
    } else {
      publish(session, board(session));
    }
  };

  return {
    overviewFor,
    overview,
    count,
    board,
    restore,
    select,
    apply,
    position,
    setChapters,
    showReadyChapters,
    noteScroll,
    showChapter,
    diffFor,
    setHistory,
    setFileCollapsed,
    setFileContext,
    setFileTests,
    setSectionCollapsed,
    reset,
  };
}

/** Whether anything in the file is not yet kept: its review baseline differs from current. */
export function isPending(diff: ReviewFileDiff): boolean {
  return diff.baselineRevision !== diff.revision;
}

/** Whether the file shows no markers at all: its accepted anchor equals current. */
export function isFullyAccepted(diff: ReviewFileDiff): boolean {
  return diff.acceptedBaselineRevision === diff.revision;
}

/** Whether a file still has anything to show: pending changes, or kept ones in its reviewed band. */
export function hasReviewChanges(diff: ReviewFileDiff): boolean {
  return isPending(diff) || diff.acceptedBaselineRevision !== diff.baselineRevision;
}

/** How much of a file's diff has been kept, as the review strip and file picker show it. */
export function reviewProgress(file: ReviewFileView): { total: number; fraction: number } {
  const { added, removed, pendingLines } = file.summary();
  const total = added + removed;
  if (file.loaded() && !file.pending()) return { total, fraction: 1 };
  return { total, fraction: total === 0 ? 0 : Math.max(0, total - pendingLines) / total };
}
