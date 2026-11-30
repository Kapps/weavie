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
import { asideRefusal } from "../../agent/agent-controls-store";
import type { ClientSession } from "../../bridge";
import { isSelected } from "../../bridge";
import { setContext } from "../../commands/context";
import { interfaceLine } from "../../fonts";
import type { FileModelScope } from "../editor-host";
import { normalizePath, repoRelativePath, samePath } from "../fs-path";
import type { InlineDiff, ReviewScopeState } from "../inline-diff";
import { activeTabFor } from "../session-store";
import type { TabOwner } from "../tab-owner";
import { overviewRequested, settleOverviewRequest } from "./overview/overview-request";
import { SessionOverview } from "./overview/SessionOverview";
import { ReviewChapterBar } from "./ReviewChapterBar";
import { ReviewChapterHeading } from "./ReviewChapterHeading";
import { ReviewFileMap } from "./ReviewFileMap";
import { ReviewFileSection } from "./ReviewFileSection";
import { ReviewFileSwitcher } from "./ReviewFileSwitcher";
import { estimatedEditorHeight } from "./review-context";
import { keepFold } from "./review-fold";
import { reviewHistoryHandlers } from "./review-history-handlers";
import { createMountWindow } from "./review-mount-window";
import { createReviewScroll, type ReviewScroll } from "./review-scroll";
import type {
  LineSpan,
  ReviewFile,
  ReviewFileDiff,
  ReviewFileView,
  ReviewOverview,
} from "./review-store";
import { createReviewSurface, type UnifiedReviewSurface } from "./review-surface";
import { createParkedNavigation, createParkedToolbar, mountReviewToolbar } from "./review-toolbar";
import { UnifiedReviewHeader } from "./UnifiedReviewHeader";

// The file header (a line + 16px) plus the section's 2px border-block (unified-review.css).
const sectionHeaderHeight = (): number => interfaceLine() + 18;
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
  /** The reader scrolled. */
  onScrolled: (session: ClientSession) => void;
  /** Puts a chapter on screen in One Chapter order. */
  onShowChapter: (session: ClientSession, target: { id: number } | { path: string }) => void;
  /** Keeps a chapter's pending files; false when it has none. */
  onKeepChapter: (session: ClientSession, id: number) => boolean;
  bindSurface: (surface: UnifiedReviewSurface) => () => void;
  clear: () => void;
  configureDiff: (
    tab: TabOwner,
    inline: InlineDiff,
    uri: string,
    diff: ReviewFileDiff,
    reveal: (file: ReviewFile, line: number) => void,
    fail: (error: unknown) => void,
  ) => void;
  /** Resolve a changed file's working copy for its section editor; released when this surface unmounts. */
  createCopyScope: () => FileModelScope;
}): JSX.Element {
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
  // The selected file, else the first file on screen. Memoised because several consumers ask per frame, and it
  // takes the viewport height from the scroll owner rather than the DOM: a read there forces a synchronous layout.
  const visibleFile = createMemo((): number | undefined => {
    const path = selectedPath();
    if (path !== null) {
      const index = props.overview().files.findIndex((file) => samePath(file.summary().path, path));
      if (index >= 0) return index;
    }
    const owner = scroll();
    if (owner === undefined) return undefined;
    const top = viewTop();
    const bottom = top + owner.getViewportHeight();
    return rows().find((item) => item.start < bottom && item.end > top)?.index;
  });
  const setVisibleFile = (index: number): void => {
    setSelectedPath(props.overview().files[index]?.summary().path ?? null);
  };

  const copies = props.createCopyScope();
  onCleanup(() => copies.dispose());

  const displayPath = (path: string): string => {
    const workspace = props.session.state.lsp.current?.workspace;
    return workspace === undefined ? path : repoRelativePath(workspace, path);
  };
  const files = (): ReviewFileView[] => props.overview().files;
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

  let collapseSnapshot = new Map<string, boolean>();
  createEffect(() => {
    const next = new Map<string, boolean>();
    files().forEach((file, index) => {
      const key = `${sessionKey()}\0${normalizePath(file.summary().path)}`;
      const collapsed = file.collapsed();
      next.set(key, collapsed);
      const previous = collapseSnapshot.get(key);
      if (previous !== undefined && previous !== collapsed) {
        virtualizer.resizeItem(index, estimatedFileSize(file));
      }
    });
    collapseSnapshot = next;
  });

  const setFileCollapsed = (file: ReviewFileView, collapsed: boolean): void => {
    props.onFileCollapsed(props.session, file.summary().path, collapsed);
  };

  const [controlsRevision, setControlsRevision] = createSignal(0);
  const changed = (): void => {
    setControlsRevision((value) => value + 1);
    props.changed();
  };
  const surface = createReviewSurface({
    active: () => isSelected(props.session) && activeTabFor(props.session) === props.tab,
    signal: props.tab.signal,
    clear: props.clear,
    getScrollTop: () => scroll()!.getScrollTop(),
    setScrollTop: (top) => {
      setAnchorPath(undefined);
      scroll()!.setScrollTop(top);
    },
    focus: () => scroller?.focus(),
    changed,
    files,
    currentIndex: visibleFile,
    select: (index) => {
      setAnchorPath(props.overview().files[index]?.summary().path);
      setVisibleFile(index);
      props.changed();
    },
    expand: (file) => setFileCollapsed(file, false),
    scrollToIndex: (index) => virtualizer.scrollToIndex(index, { align: "start" }),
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
  // The chapter being read: the one holding the file on screen.
  const currentChapter = createMemo(() => {
    const file = files()[visibleFile() ?? 0];
    return file === undefined
      ? undefined
      : chapters().find((chapter) => chapter.files.includes(file));
  });
  const revealChapter = (id: number): boolean => {
    const chapter = chapters().find((candidate) => candidate.id === id);
    if (chapter === undefined) return false;
    props.onShowChapter(props.session, { id });
    const index = files().indexOf(chapter.files[0]!);
    if (index < 0) return false;
    // To the row's top, where the heading is, not to the file's first change.
    surface.takeControl();
    setAnchorPath(files()[index]!.summary().path);
    setVisibleFile(index);
    virtualizer.scrollToIndex(index, { align: "start" });
    return true;
  };
  const stepChapter = (delta: 1 | -1): boolean => {
    const at = chapters().indexOf(currentChapter()!);
    const to = chapters()[at + delta];
    return at >= 0 && to !== undefined && revealChapter(to.id);
  };
  const keepChapter = (id: number | undefined): boolean => {
    const chapter =
      id === undefined ? currentChapter() : chapters().find((candidate) => candidate.id === id);
    if (chapter === undefined) return false;
    const next = chapters()[chapters().indexOf(chapter) + 1];
    const kept = props.onKeepChapter(props.session, chapter.id);
    if (kept && next !== undefined) revealChapter(next.id);
    return kept;
  };
  const goToFile = (path: string | undefined): boolean => {
    if (path === undefined) {
      pickFile(undefined);
      return true;
    }
    props.onShowChapter(props.session, { path });
    const index = files().findIndex(
      (file) => samePath(file.summary().path, path) || displayPath(file.summary().path) === path,
    );
    if (index < 0) throw new Error(`${displayPath(path)} is not in this review.`);
    revealFile(index);
    return true;
  };
  const revealLine = (path: string, line: number): boolean => {
    props.onShowChapter(props.session, { path });
    if (!files().some((file) => samePath(file.summary().path, path))) return false;
    surface.reveal(path, line);
    return true;
  };
  const summary = () => {
    const index = visibleFile();
    const count = files().length;
    return {
      fileCount: count,
      label: props.overview().label,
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
          return actions && { ...actions, goToFile, revealLine, keepChapter, stepChapter };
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
    surface.takeControl();
  };
  onMount(() => {
    const element = scroller!;
    const owner = createReviewScroll(element, virtualList!);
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
  const showOverview = (): void => {
    surface.takeControl();
    setAnchorPath(undefined);
    setSelectedPath(null);
    // Through the virtualizer, so the jump replaces any scroll it is still settling toward a file.
    virtualizer.scrollToOffset(0);
    scroller!.focus({ preventScroll: true });
  };
  createEffect(() => {
    if (scroll() === undefined || !overviewRequested(props.session)) return;
    settleOverviewRequest(props.session);
    showOverview();
  });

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
    <section class="unified-review" data-kind="editor" data-review-mode="unified" data-editor-theme>
      <UnifiedReviewHeader
        overview={props.overview}
        session={props.session}
        showIdentity={pastTitle}
        onOverview={showOverview}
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
      <ReviewFileMap
        overview={props.overview}
        current={visibleFile}
        displayPath={displayPath}
        onReveal={revealFile}
      />
      <ReviewChapterBar
        chapter={() => (pastTitle() ? currentChapter() : undefined)}
        count={() => chapters().filter((chapter) => chapter.number > 0).length}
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
            onChapter={(id) => void revealChapter(id)}
            setForSession={props.onSectionCollapsed}
            submit={() => !pastTitle()}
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
              const file = () => {
                const index = row()?.index;
                return index === undefined ? undefined : files()[index];
              };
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
                          fileCount={files().length}
                          onStep={(delta) =>
                            revealFile((item().index + delta + files().length) % files().length)
                          }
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
                              (file, line) => surface.reveal(file.path, line),
                              fail,
                            )
                          }
                          openCopy={(diff) =>
                            copies.open(diff.path, diff.revision === null ? "" : null)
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
                            <Show when={chapterOpenedBy(view())}>
                              {(chapter) => (
                                <ReviewChapterHeading
                                  chapter={chapter()}
                                  walkRefusal={() => asideRefusal(props.session) ?? ""}
                                  onChapter={(number) =>
                                    void revealChapter(
                                      chapters().find((candidate) => candidate.number === number)
                                        ?.id ?? -1,
                                    )
                                  }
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
