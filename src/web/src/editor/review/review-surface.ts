import { notify } from "../../notify/notify";
import { normalizePath } from "../fs-path";
import type { TextLocation } from "../nav-history";
import { isAbortError, type TabPresenter } from "../tab-owner";
import { reviewed } from "./review-chapters";
import type { ReviewEditor } from "./review-editor";
import { hasReviewChanges, type ReviewFileView } from "./review-store";

interface ReviewViewState {
  location: TextLocation | null;
  scrollTop: number;
}

// `line` is a navigation to a line, which opens a fold; `location` puts back a saved place as it was; `chapter-start`
// is the heading above a chapter's first file, which stays as folded as it was.
type ReviewAlignment = "location" | "line" | "file-start" | "chapter-start";

export interface UnifiedReviewSurface extends Omit<TabPresenter, "signal"> {
  dispose(): void;
  refresh(): void;
  takeControl(): void;
  reveal(path: string, line: number): void;
  /** Opens a file at its top, with the cursor on its first change. */
  revealFile(path: string, line: number): void;
  /** Brings the heading above a chapter's first file to the top. */
  revealChapter(first: ReviewFileView): void;
  /** Moves on from a finished file: to the next chapter once its own is finished, else to the next pending file. */
  moveOn(path: string): void;
  /** Whether a mounted file shows all it will: its painted diff, why that failed, or nothing. */
  shown(file: ReviewFileView): boolean;
}

export interface ReviewSectionRegistry {
  set(path: string, section: ReviewEditor): void;
  clear(path: string, section: ReviewEditor): void;
  empty(path: string): void;
  failed(path: string, error: unknown): void;
}

/** Resolves exact file destinations through the virtualizer; hunk navigation belongs to InlineDiff. */
export function createReviewSurface(surface: {
  changed(): void;
  active(): boolean;
  signal: AbortSignal;
  clear(): void;
  getScrollTop(): number;
  setScrollTop(top: number): void;
  files(): ReviewFileView[];
  /** Puts the chapter holding a file on screen in One Chapter order. */
  show(path: string): void;
  /** Moves on from the chapter `file` was the last to finish; false when it finished none. */
  finishChapter(file: ReviewFileView): boolean;
  /** The active file's index: the selected file, else the first on screen, else undefined. */
  currentIndex(): number | undefined;
  /** The selected file's index, else undefined. */
  selectedIndex(): number | undefined;
  select(index: number, path: string, line: number): void;
  expand(file: ReviewFileView): void;
  scrollToIndex(index: number): void;
  focus(): void;
  /** Notes where focus is as a reveal starts; when it lands, `focus` runs unless the user has gone elsewhere. */
  captureFocus(): (focus: () => void) => void;
}): UnifiedReviewSurface & { sections: ReviewSectionRegistry } {
  const sections = new Map<string, ReviewEditor>();
  const lifetime = new AbortController();
  const failures = new Map<string, unknown>();
  let pending: {
    location: TextLocation;
    alignment: ReviewAlignment;
    ready: boolean;
    finish(): void;
    fail(error: unknown): void;
    cancel(): void;
  } | null = null;
  let selectedFile: ReviewFileView | undefined;
  let selectedPending = false;
  const indexOf = (path: string): number =>
    surface.files().findIndex((file) => normalizePath(file.summary().path) === normalizePath(path));
  const shown = (file: ReviewFileView): boolean => {
    const key = normalizePath(file.summary().path);
    const diff = file.diff();
    return (
      sections.has(key) ||
      failures.has(key) ||
      file.collapsed() ||
      (file.loaded() && (diff === null || !hasReviewChanges(diff)))
    );
  };
  const settle = (): void => {
    if (pending === null || !pending.ready) return;
    const section = sections.get(normalizePath(pending.location.path));
    if (section === undefined) {
      const file = surface.files()[indexOf(pending.location.path)];
      if (file === undefined) {
        pending.fail(new Error("This file is no longer in the review."));
        return;
      }
      if (!shown(file)) return;
      const operation = pending;
      pending = null;
      operation.finish();
      return;
    }
    const operation = pending;
    pending = null;
    if (operation.alignment === "file-start") section.revealFileStart(operation.location.line);
    else if (operation.alignment === "line") section.reveal(operation.location);
    else if (operation.alignment === "location") section.restore(operation.location);
    operation.finish();
  };
  const currentFile = (): ReviewFileView | undefined => {
    const index = surface.currentIndex();
    return index === undefined ? undefined : surface.files()[index];
  };
  const activeSection = (): ReviewEditor | undefined => {
    const file = currentFile();
    return file === undefined ? undefined : sections.get(normalizePath(file.summary().path));
  };
  const restore = (
    location: TextLocation,
    signal: AbortSignal,
    alignment: ReviewAlignment,
  ): Promise<void> => {
    pending?.cancel();
    const index = indexOf(location.path);
    if (index < 0) return Promise.reject(new Error("This file is no longer in the review."));
    const key = normalizePath(location.path);
    // A chapter's heading shows whether or not its first file opens.
    if (failures.has(key) && alignment !== "chapter-start")
      return Promise.reject(failures.get(key));
    const validity = AbortSignal.any([signal, surface.signal, lifetime.signal]);
    return new Promise((resolve, reject) => {
      const complete = (settle: () => void): void => {
        if (pending === operation) pending = null;
        validity.removeEventListener("abort", cancel);
        settle();
      };
      const fail = (error: unknown): void => complete(() => reject(error));
      const cancel = (): void =>
        fail(new DOMException("Review navigation cancelled", "AbortError"));
      const operation = {
        location,
        alignment,
        ready: false,
        cancel,
        fail,
        finish: () => complete(resolve),
      };
      pending = operation;
      if (validity.aborted) {
        cancel();
        return;
      }
      validity.addEventListener("abort", cancel, { once: true });
      surface.select(index, location.path, location.line);
      queueMicrotask(() => {
        if (pending !== operation) return;
        surface.scrollToIndex(index);
        requestAnimationFrame(() => {
          if (pending !== operation) return;
          operation.ready = true;
          settle();
        });
      });
    });
  };
  const focus = (): void => {
    // With no file selected, as at the overview, focusing the first file on screen would select it.
    const section = surface.selectedIndex() === undefined ? undefined : activeSection();
    if (section === undefined) surface.focus();
    else section.focus();
  };
  const reveal = (location: TextLocation, alignment: ReviewAlignment): void => {
    const land = surface.captureFocus();
    surface.show(location.path);
    const file = surface.files()[indexOf(location.path)];
    if (file !== undefined && alignment !== "chapter-start") surface.expand(file);
    void restore(location, lifetime.signal, alignment)
      .then(() => land(focus))
      .catch((error: unknown) => {
        if (!isAbortError(error)) notify("warn", String(error));
      });
  };
  const revealChapter = (first: ReviewFileView): void => {
    const { path, line } = first.summary();
    reveal({ path, line }, "chapter-start");
  };
  const moveOn = (file: ReviewFileView): void => {
    if (surface.finishChapter(file)) return;
    const files = surface.files();
    const at = files.indexOf(file);
    const next = [...files.slice(at + 1), ...files.slice(0, at)].find((other) => !reviewed(other));
    if (next === undefined) return;
    const { path, line } = next.summary();
    reveal({ path, line }, "file-start");
  };
  const advanceReviewedFile = (): void => {
    const file = currentFile();
    const isPending = file?.pending() === true;
    const completed = file === selectedFile && selectedPending && !isPending;
    selectedFile = file;
    selectedPending = isPending;
    if (file !== undefined && completed && surface.active()) moveOn(file);
  };
  return {
    text: true,
    capture: () => {
      const file = currentFile();
      const location =
        activeSection()?.capture() ??
        (file === undefined ? null : { path: file.summary().path, line: file.summary().line });
      // A visible file supplies commands with a text target. Only a selected file owns the saved position.
      const state = {
        location: surface.selectedIndex() === undefined ? null : location,
        scrollTop: surface.getScrollTop(),
      };
      return { state, text: location };
    },
    restore: async (placement, signal) => {
      signal.throwIfAborted();
      surface.clear();
      const saved =
        "viewState" in placement ? (placement.viewState as ReviewViewState | null) : null;
      if (saved?.location != null) {
        surface.show(saved.location.path);
        if (indexOf(saved.location.path) >= 0) {
          await restore(saved.location, signal, "location");
        } else {
          notify("warn", "This saved location is no longer in the review.");
        }
      } else if (saved !== null) {
        surface.setScrollTop(saved.scrollTop);
      }
      signal.throwIfAborted();
    },
    focus,
    dispose: () => lifetime.abort(),
    takeControl: () => pending?.cancel(),
    refresh: () => {
      settle();
      advanceReviewedFile();
      activeSection()?.inline.refreshPresentation();
    },
    actions: () => activeSection()?.inline.captureActions(),
    reveal: (path, line) => reveal({ path, line }, "line"),
    revealFile: (path, line) => reveal({ path, line }, "file-start"),
    revealChapter,
    shown,
    moveOn: (path) => {
      const file = surface.files()[indexOf(path)];
      if (file !== undefined) moveOn(file);
    },
    sections: {
      empty: () => settle(),
      failed: (path, error) => {
        failures.set(normalizePath(path), error);
        if (pending !== null && normalizePath(pending.location.path) === normalizePath(path))
          pending.fail(error);
      },
      set: (path, section) => {
        failures.delete(normalizePath(path));
        sections.set(normalizePath(path), section);
        settle();
        surface.changed();
      },
      clear: (path, section) => {
        const key = normalizePath(path);
        if (sections.get(key) === section) {
          sections.delete(key);
          surface.changed();
        }
      },
    },
  };
}
