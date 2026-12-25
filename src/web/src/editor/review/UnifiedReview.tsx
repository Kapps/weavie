import { createVirtualizer, observeElementRect } from "@tanstack/solid-virtual";
import {
  batch,
  createEffect,
  createMemo,
  createSignal,
  For,
  type JSX,
  onCleanup,
  onMount,
  Show,
  untrack,
} from "solid-js";
import type { ClientSession } from "../../bridge";
import { isSelected } from "../../bridge";
import { evaluateWhen, setContext } from "../../commands/context";
import { interfaceLine } from "../../fonts";
import type { FileModelScope } from "../editor-host";
import { normalizePath, repoRelativePath, samePath } from "../fs-path";
import type { InlineDiff, ReviewScopeState } from "../inline-diff";
import { activeTabFor } from "../session-store";
import type { TabOwner } from "../tab-owner";
import { SessionOverview } from "./overview/SessionOverview";
import { ReviewChapterBar } from "./ReviewChapterBar";
import { ReviewChapterHeading } from "./ReviewChapterHeading";
import { ReviewFileMap } from "./ReviewFileMap";
import { ReviewFileSection } from "./ReviewFileSection";
import { ReviewFileSwitcher } from "./ReviewFileSwitcher";
import { ReviewNoticeBars } from "./ReviewNoticeBars";
import { createChapterNavigation } from "./review-chapter-navigation";
import { estimatedEditorHeight } from "./review-context";
import { keepFold } from "./review-fold";
import { reviewHistoryHandlers } from "./review-history-handlers";
import { createMountWindow } from "./review-mount-window";
import { createReviewScroll, type ReviewScroll } from "./review-scroll";
import type {
  LineSpan,
  ReviewFileDiff,
  ReviewFileView,
  ReviewOverview,
  ReviewTest,
  ReviewWalk,
} from "./review-store";
import { createReviewSurface, type UnifiedReviewSurface } from "./review-surface";
import { createParkedNavigation, createParkedToolbar, mountReviewToolbar } from "./review-toolbar";
import { UnifiedReviewHeader } from "./UnifiedReviewHeader";

// The file header (a line + 17px) plus the section's 2px border-block (unified-review.css).
const sectionHeaderHeight = (): number => interfaceLine() + 19;
const FILE_GAP = 20;

export function UnifiedReview(props: {
  scope: ReviewScopeState;
  overview: () => ReviewOverview;
  session: ClientSession;
  tab: TabOwner;
  changed: () => void;
  onFileCollapsed: (session: ClientSession, path: string, collapsed: boolean) => void;
  onSectionCollapsed: (session: ClientSession, section: string, collapsed: boolean) => void;
  onRevealContext: (session: ClientSession, path: string, span: LineSpan) => void;
  onSetTests: (session: ClientSession, path: string, tests: readonly ReviewTest[]) => void;
  /** The reader scrolled. */
  onScrolled: (session: ClientSession) => void;
  /** Puts the chapter holding a file on screen in One Chapter order. */
  onShowChapter: (session: ClientSession, path: string) => void;
  /** Keeps a chapter's pending files; false when it has none. */
  onKeepChapter: (session: ClientSession, id: number) => boolean;
  bindSurface: (surface: UnifiedReviewSurface) => () => void;
  clear: () => void;
  configureDiff: (
    tab: TabOwner,
    inline: InlineDiff,
    uri: string,
    diff: ReviewFileDiff,
    walk: ReviewWalk,
    fail: (error: unknown) => void,
  ) => void;
  /** Resolve a changed file's working copy for its section editor; released when this surface unmounts. */
  createCopyScope: () => FileModelScope;
}): JSX.Element {
  let root!: HTMLElement;
  let scroller: HTMLElement | undefined;
  let virtualList: HTMLDivElement | undefined;
  let toolbarHost: HTMLElement | undefined;
  const [scroll, setScroll] = createSignal<ReviewScroll>();
  const sizeVirtualList = (height: number): void => {
    scroll()?.setContentHeight(height);
  };
  const [selectedPath, setSelectedPath] = createSignal<string | null>(null);
  const [viewTop, setViewTop] = createSignal(0);
  const [anchorPath, setAnchorPath] = createSignal<string>();
  const selectedFile = (): number | undefined => {
    const path = selectedPath();
    const index =
      path === null ? -1 : files().findIndex((file) => samePath(file.summary().path, path));
    return index < 0 ? undefined : index;
  };
  // The selected file, else the first file on screen. Memoised because several consumers ask per frame, and it
  // takes the viewport height from the scroll owner rather than the DOM: a read there forces a synchronous layout.
  const visibleFile = createMemo((): number | undefined => {
    const selected = selectedFile();
    if (selected !== undefined) return selected;
    const owner = scroll();
    if (owner === undefined) return undefined;
    const top = viewTop();
    const bottom = top + owner.getViewportHeight();
    return rows().find((item) => item.start < bottom && item.end > top)?.index;
  });
  const setVisibleFile = (index: number): void => {
    setSelectedPath(files()[index]?.summary().path ?? null);
  };

  const copies = props.createCopyScope();
  onCleanup(() => copies.dispose());

  const displayPath = (path: string): string => {
    const workspace = props.session.state.lsp.current?.workspace;
    return workspace === undefined ? path : repoRelativePath(workspace, path);
  };
  // The files on screen, which every index here counts.
  const files = (): ReviewFileView[] => props.overview().shown;
  const sessionKey = (): string =>
    `${props.session.address.slot}\0${props.session.address.incarnation}`;
  const editorHeights = new WeakMap<ReviewFileView, number>();
  const editorHeight = (file: ReviewFileView): number =>
    editorHeights.get(file) ?? estimatedEditorHeight(file.summary().added, file.summary().removed);
  const chapters = () => props.overview().chapters;
  // The chapter a file opens, whose heading rides above that file's header.
  const chapterOpenedBy = (file: ReviewFileView) =>
    chapters().find((chapter) => chapter.files[0] === file);
  const estimatedFileSize = (file: ReviewFileView): number => {
    const heading = chapterOpenedBy(file) === undefined ? 0 : 6 * interfaceLine();
    if (file.collapsed()) {
      return heading + sectionHeaderHeight();
    }
    return heading + sectionHeaderHeight() + editorHeight(file);
  };
  // The session overview sits above the diffs; the list starts below it, so row indices stay file indices.
  let overviewElement: HTMLElement | undefined;
  let titleElement: HTMLElement | undefined;
  let noticesElement: HTMLDivElement | undefined;
  const [overviewHeight, setOverviewHeight] = createSignal(0);
  // Once the overview's title scrolls away, the review header takes over naming the session.
  const [titleBottom, setTitleBottom] = createSignal(0);
  const measureTitle = (): void => {
    setTitleBottom(
      titleElement!.getBoundingClientRect().bottom - overviewElement!.getBoundingClientRect().top,
    );
  };
  // Memoised: it reads the scroll position, so its readers must only rerun when it flips, not every frame.
  const pastTitle = createMemo(() => viewTop() >= titleBottom());
  // Content below the overview keeps its place on screen when the overview grows or shrinks above it.
  const resizeOverview = (height: number): void => {
    // A hidden tab reports no height; only a laid-out overview moves the list.
    if (!overviewElement!.checkVisibility()) return;
    const previous = overviewHeight();
    setOverviewHeight(height);
    measureTitle();
    const owner = scroll()!;
    if (owner.getScrollTop() > previous)
      mountWindow.correcting(() => owner.shift(height - previous, virtualizer.getTotalSize()));
    else sizeVirtualList(virtualizer.getTotalSize());
  };
  const itemKey = (index: number): string | number => {
    const path = files()[index]?.summary().path;
    return path === undefined ? index : `${sessionKey()}\0${path}`;
  };
  const filesByKey = createMemo(() => {
    const shown = files();
    return untrack(() => new Map(shown.map((file, index) => [String(itemKey(index)), file])));
  });
  const mountWindow = createMountWindow({
    keyAt: (index) => untrack(() => itemKey(index)),
    rendered: () => untrack(() => rows().length > 0),
    // The virtualizer's size cache, current as soon as a file is measured, unlike its measurements list.
    sizeAt: (index) =>
      virtualizer.itemSizeCache.get(itemKey(index)) ?? virtualizer.options.estimateSize(index),
    screen: () => virtualizer.scrollRect?.height ?? 0,
  });
  const rows = () => virtualizer.getVirtualItems();
  const rowKeys = (): string[] => rows().map((row) => String(row.key));
  const virtualizer = createVirtualizer<HTMLElement, HTMLElement>({
    get count() {
      return files().length;
    },
    estimateSize: (index) => {
      const file = files()[index];
      return file === undefined ? 120 : estimatedFileSize(file);
    },
    getItemKey: itemKey,
    getScrollElement: () => scroll()?.viewport ?? null,
    // A taller viewport fits more files in the screens ahead, with no range change to say so.
    observeElementRect: (instance, callback) =>
      observeElementRect(instance, (rect) => {
        callback(rect);
        mountWindow.changed();
      }),
    // Report the gesture truthfully. While the review is scrolling the virtualiser still registers a new section
    // with its ResizeObserver but skips its own synchronous measurement, so the size arrives from that observer's
    // entry instead of a `getBoundingClientRect` that forces a layout mid-gesture. Claiming a settled scroll, as
    // this did before, took the forced read on every section that came into view.
    observeElementOffset: (_instance, callback) => {
      const owner = scroll()!;
      callback(owner.getScrollTop(), false);
      let moved = false;
      let settling = false;
      let stopped = false;
      const settle = (): void => {
        if (stopped) return;
        if (moved) {
          moved = false;
          requestAnimationFrame(settle);
          return;
        }
        settling = false;
        callback(owner.getScrollTop(), false);
      };
      const scrolled = (userInitiated: boolean): void => {
        mountWindow.scrolled(owner.getScrollTop());
        // A programmatic scroll arriving while the review is still — a saved-position restore, a Find or
        // go-to-line reveal, the scroll-into-view on focus — must let the virtualiser measure a section as it
        // mounts, or it lands against an estimate. One arriving mid-gesture belongs to that gesture: the
        // virtualiser's own size corrections write the scroll position this way, and flapping the flag per frame
        // would re-render the list on every edge.
        if (!userInitiated && !settling) {
          callback(owner.getScrollTop(), false);
          return;
        }
        moved = true;
        callback(owner.getScrollTop(), true);
        if (settling) return;
        settling = true;
        requestAnimationFrame(settle);
      };
      // One batch: the rest ends and the virtualizer takes the new position before the files are recomputed.
      const unsubscribe = owner.onScroll((userInitiated) => batch(() => scrolled(userInitiated)));
      // The pending frame outlives the subscription, so it has to be stopped too: reporting a settled scroll after
      // teardown would call back into a virtualiser that is already gone.
      return () => {
        stopped = true;
        unsubscribe();
      };
    },
    gap: FILE_GAP,
    get paddingStart() {
      return overviewHeight() + FILE_GAP;
    },
    scrollToFn: (offset, options, instance) => {
      const owner = scroll()!;
      // A size correction above the viewport carries any wheel glide along instead of cancelling it.
      const adjustments = options.adjustments;
      if (adjustments !== undefined) {
        mountWindow.correcting(() => owner.shift(adjustments, instance.getTotalSize()));
        return;
      }
      sizeVirtualList(instance.getTotalSize());
      owner.setScrollTop(offset);
    },
    // Observer snapshots must apply before navigation, not overwrite newer explicit sizes next frame.
    measureElement: (element, entry, instance) =>
      entry === undefined
        ? (instance.itemSizeCache.get(
            instance.options.getItemKey(instance.indexFromElement(element)),
          ) ?? element.getBoundingClientRect().height)
        : entry.borderBoxSize[0]!.blockSize,
    onChange: (instance) => {
      sizeVirtualList(instance.getTotalSize());
      mountWindow.changed();
    },
    overscan: 1,
    get rangeExtractor() {
      return mountWindow.extractor();
    },
  });
  createEffect(() => sizeVirtualList(virtualizer.getTotalSize()));

  // Kept for files off screen too: one folded or opened while another chapter shows returns at a new size.
  const collapseSnapshot = new Map<string, boolean>();
  createEffect(() => {
    files().forEach((file, index) => {
      const key = `${sessionKey()}\0${normalizePath(file.summary().path)}`;
      const collapsed = file.collapsed();
      const previous = collapseSnapshot.get(key);
      collapseSnapshot.set(key, collapsed);
      if (previous !== undefined && previous !== collapsed) {
        virtualizer.resizeItem(index, estimatedFileSize(file));
      }
    });
  });

  const setFileCollapsed = (file: ReviewFileView, collapsed: boolean): void => {
    props.onFileCollapsed(props.session, file.summary().path, collapsed);
  };

  const [controlsRevision, setControlsRevision] = createSignal(0);
  const changed = (): void => {
    setControlsRevision((value) => value + 1);
    props.changed();
  };
  const scrollToFileStart = (index: number): void => {
    // The file anchor handles later size changes. A second target in the virtualizer would outlive user input.
    const file = virtualizer.measurementsCache[index];
    if (file !== undefined) scroll()!.land(file.start);
  };
  const surface = createReviewSurface({
    active: () => isSelected(props.session) && activeTabFor(props.session) === props.tab,
    signal: props.tab.signal,
    clear: props.clear,
    getScrollTop: () => scroll()!.getScrollTop(),
    setScrollTop: (top) => scrollTo(top),
    focus: () => scroller?.focus(),
    // Not the app's DeferredFocus: a step to another chapter closes the focused editor, which would end that one.
    captureFocus: () => {
      const from = document.activeElement;
      return (focus) => {
        const at = document.activeElement;
        const kept = at === from || at === document.body || root.contains(at);
        if (kept && !evaluateWhen("omnibarOpen")) focus();
      };
    },
    changed,
    files,
    show: (path) => props.onShowChapter(props.session, path),
    finishChapter: (file) => chapterNav.finish(file),
    currentIndex: visibleFile,
    selectedIndex: selectedFile,
    select: (index) => {
      setAnchorPath(files()[index]?.summary().path);
      setVisibleFile(index);
      props.changed();
    },
    expand: (file) => setFileCollapsed(file, false),
    scrollToIndex: scrollToFileStart,
  });
  onCleanup(() => surface.dispose());
  createEffect(() => {
    files();
    surface.refresh();
  });
  const revealFile = (index: number): void => {
    const file = files()[index]?.summary();
    if (file !== undefined) surface.revealFile(file.path, file.line);
  };
  // The file list opens under a file name: the clicked one, else the current file's pinned header.
  const [pickerAnchor, setPickerAnchor] = createSignal<HTMLElement>();
  const pickFile = (anchor: HTMLElement | undefined): void => {
    setPickerAnchor(
      anchor ??
        scroller?.querySelector<HTMLElement>(
          `.unified-review-file[data-index="${visibleFile() ?? 0}"] .unified-review-file-name`,
        ) ??
        undefined,
    );
  };
  const chapterNav = createChapterNavigation({
    chapters,
    files,
    visibleFile,
    keep: (id) => props.onKeepChapter(props.session, id),
    open: surface.revealChapter,
    openFile: (file) => surface.revealFile(file.summary().path, file.summary().line),
  });
  const goToFile = (path: string | undefined): boolean => {
    if (path === undefined) {
      pickFile(undefined);
      return true;
    }
    const file = props
      .overview()
      .files.map((view) => view.summary())
      .find((summary) => samePath(summary.path, path) || displayPath(summary.path) === path);
    if (file === undefined) throw new Error(`${displayPath(path)} is not in this review.`);
    surface.revealFile(file.path, file.line);
    return true;
  };
  const revealLine = (path: string, line: number): boolean => {
    if (!props.overview().files.some((file) => samePath(file.summary().path, path))) return false;
    surface.reveal(path, line);
    return true;
  };
  const summary = () => {
    const index = visibleFile();
    const count = files().length;
    return {
      fileCount: count,
      stepIn: () => revealFile(index ?? 0),
      nextFile: () => revealFile(index === undefined ? 0 : (index + 1) % count),
      prevFile: () => revealFile(((index ?? 0) - 1 + count) % count),
    };
  };
  const history = reviewHistoryHandlers(props.session, () => {
    const presentation = props.tab.presentation;
    return ({ path, line }) => {
      if (
        !presentation?.signal.aborted &&
        isSelected(props.session) &&
        activeTabFor(props.session) === props.tab
      )
        surface.reveal(path, line);
    };
  });
  const parkedActions = () =>
    files().length === 0
      ? undefined
      : {
          ...createParkedNavigation(summary()),
          undoKeep: () => {
            history.onUndoKeep();
            return true;
          },
          undoRevert: () => {
            history.onUndoRevert();
            return true;
          },
          redoReview: () => {
            history.onRedo();
            return true;
          },
        };
  createEffect(() =>
    onCleanup(
      props.bindSurface({
        ...surface,
        actions: () => {
          const actions = surface.actions() ?? parkedActions();
          return (
            actions && {
              ...actions,
              goToFile,
              revealLine,
              keepChapter: chapterNav.keep,
              stepChapter: chapterNav.step,
            }
          );
        },
      }),
    ),
  );
  createEffect(() => {
    controlsRevision();
    visibleFile();
    const overview = props.overview();
    setContext("diffActive", overview.files.length > 0);
    if (surface.actions() !== undefined || overview.files.length === 0) return;
    const controls = createParkedToolbar(
      summary(),
      {
        ...summary(),
        undo: history.onUndoLast,
        redo: history.onRedo,
      },
      overview.history,
    );
    if (toolbarHost !== undefined) mountReviewToolbar(toolbarHost, controls.bar);
    onCleanup(() => controls.bar.remove());
  });

  // A navigated file holds its place while files above it measure, until the user takes over.
  createEffect(() => {
    const path = anchorPath();
    const index =
      path === undefined ? -1 : files().findIndex((file) => samePath(file.summary().path, path));
    virtualizer.shouldAdjustScrollPositionOnItemSizeChange =
      index < 0 ? keepFold : (item) => item.index < index;
  });
  const followViewport = (): void => {
    setAnchorPath(undefined);
    scroll()!.stay();
    surface.takeControl();
  };
  onMount(() => {
    const element = scroller!;
    const owner = createReviewScroll(element, virtualList!, noticesElement!, () =>
      rows().every(({ index }) => {
        const file = files()[index];
        return file === undefined || surface.shown(file);
      }),
    );
    // Measured inside the laid-out scroller, before any saved position is restored against the list below it.
    setOverviewHeight(overviewElement!.getBoundingClientRect().height);
    measureTitle();
    const observer = new ResizeObserver(([entry]) =>
      resizeOverview(entry!.borderBoxSize[0]!.blockSize),
    );
    observer.observe(overviewElement!);
    onCleanup(() => observer.disconnect());
    setScroll(owner);
    sizeVirtualList(virtualizer.getTotalSize());
    const changedScroll = owner.onScroll((userInitiated) => {
      setViewTop(owner.getScrollTop());
      if (userInitiated) {
        setAnchorPath(undefined);
        // Within the overview no file is selected; the first one on screen stands in.
        const top = owner.getScrollTop();
        const row = virtualizer.getVirtualItemForOffset(top);
        if (top < overviewHeight() + FILE_GAP) setSelectedPath(null);
        else if (row !== undefined) setVisibleFile(row.index);
      }
      surface.refresh();
      props.changed();
    });
    onCleanup(() => {
      changedScroll();
      owner.dispose();
    });
    for (const event of ["keydown", "pointerdown", "wheel"]) {
      element.addEventListener(event, followViewport, true);
      onCleanup(() => element.removeEventListener(event, followViewport, true));
    }
    const scrolled = (): void => props.onScrolled(props.session);
    for (const event of ["keydown", "touchmove", "wheel"]) {
      element.addEventListener(event, scrolled, { capture: true, passive: true });
      onCleanup(() => element.removeEventListener(event, scrolled, true));
    }
  });
  // A position, not a file: nothing stays selected, so the file on screen is the current one.
  function scrollTo(top: number): void {
    surface.takeControl();
    setAnchorPath(undefined);
    setSelectedPath(null);
    scroll()!.setScrollTop(top);
  }

  const observe = (element: HTMLElement): void => {
    const commit = (): void => {
      if (element.isConnected) {
        virtualizer.measureElement(element);
      }
    };
    if (element.isConnected) commit();
    else queueMicrotask(commit);
  };
  const measure = (element: HTMLElement): void => {
    if (element.isConnected) {
      virtualizer.resizeItem(Number(element.dataset.index), element.getBoundingClientRect().height);
    }
  };

  return (
    <section
      class="unified-review"
      data-kind="editor"
      data-review-mode="unified"
      data-editor-theme
      ref={root}
    >
      <UnifiedReviewHeader
        overview={props.overview}
        session={props.session}
        showIdentity={pastTitle}
        onOverview={() => {
          scrollTo(0);
          scroller!.focus({ preventScroll: true });
        }}
      />
      <Show when={pickerAnchor()}>
        {(anchor) => (
          <ReviewFileSwitcher
            anchor={anchor()}
            files={files}
            current={visibleFile}
            displayPath={displayPath}
            onChoose={(index) => {
              setPickerAnchor();
              revealFile(index);
            }}
            onClose={() => setPickerAnchor()}
            onCancel={() => {
              setPickerAnchor();
              surface.focus();
            }}
          />
        )}
      </Show>
      <div class="unified-review-notices" ref={noticesElement}>
        <ReviewNoticeBars session={props.session} target={props.overview().base?.target ?? null} />
      </div>
      <ReviewFileMap
        overview={props.overview}
        current={visibleFile}
        displayPath={displayPath}
        onReveal={revealFile}
      />
      <ReviewChapterBar
        // Always there in chapter order: showing it only once the overview scrolls away would resize the scroller
        // mid-scroll, which cancels the scroll.
        chapter={chapterNav.current}
        count={() => chapters().filter((chapter) => chapter.number > 0).length}
        follows={chapterNav.follows}
      />

      <main class="unified-review-diffs" ref={scroller} tabIndex={-1}>
        <div
          class="unified-review-virtual-list"
          ref={(element) => {
            virtualList = element;
            sizeVirtualList(virtualizer.getTotalSize());
          }}
        >
          <SessionOverview
            session={props.session}
            overview={props.overview}
            files={files}
            current={visibleFile}
            displayPath={displayPath}
            onChoose={(path) => void goToFile(path)}
            onChapter={(id) => void chapterNav.reveal(id)}
            setForSession={props.onSectionCollapsed}
            ref={(element) => {
              overviewElement = element;
            }}
            titleRef={(element) => {
              titleElement = element;
            }}
          />
          <For each={rowKeys()}>
            {(key) => {
              const row = () => rows().find((candidate) => String(candidate.key) === key);
              // By its key: while a reorder settles, the row's index can briefly name another file.
              const file = () => filesByKey().get(key);
              onCleanup(() => virtualizer.measureElement(null));
              return (
                <Show when={row()}>
                  {(item) => (
                    <Show when={file()}>
                      {(view) => (
                        <ReviewFileSection
                          session={props.session}
                          tab={props.tab}
                          scroller={() => scroll()!}
                          editorHeight={() => editorHeight(view())}
                          onEditorHeight={(height) => {
                            const file = view();
                            if (editorHeights.get(file) === height) return false;
                            editorHeights.set(file, height);
                            return true;
                          }}
                          scope={props.scope}
                          displayPath={displayPath}
                          file={view}
                          index={item().index}
                          onPickFile={(anchor) =>
                            pickerAnchor() === undefined ? pickFile(anchor) : setPickerAnchor()
                          }
                          register={surface.sections}
                          active={() => visibleFile() === item().index}
                          toolbarHost={() => toolbarHost ?? null}
                          configureDiff={(inline, uri, diff, fail) =>
                            props.configureDiff(
                              props.tab,
                              inline,
                              uri,
                              diff,
                              {
                                reveal: (file, line) => surface.reveal(file.path, line),
                                finished: () => surface.moveOn(diff.path),
                              },
                              fail,
                            )
                          }
                          openCopy={(diff) =>
                            copies.open(diff.path, diff.revision === null ? "" : null)
                          }
                          setTests={(tests) =>
                            props.onSetTests(props.session, view().summary().path, tests)
                          }
                          revealContext={(span) =>
                            props.onRevealContext(props.session, view().summary().path, span)
                          }
                          measure={measure}
                          observe={observe}
                          onFocus={() => {
                            setVisibleFile(item().index);
                            props.changed();
                          }}
                          top={item().start}
                          lead={() => (
                            <Show when={chapterOpenedBy(view())} keyed>
                              {(chapter) => (
                                <ReviewChapterHeading
                                  session={props.session}
                                  chapter={chapter}
                                  follows={chapterNav.follows(chapter.id)}
                                  onChapter={(number) => void chapterNav.revealNumber(number)}
                                />
                              )}
                            </Show>
                          )}
                        />
                      )}
                    </Show>
                  )}
                </Show>
              );
            }}
          </For>
        </div>
      </main>
      <footer class="unified-review-controls" ref={toolbarHost} />
    </section>
  );
}

export default UnifiedReview;
