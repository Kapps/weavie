import type { FileAnchor } from "../files/reveal";
import { sessionNeedsReload, sessionReplaced } from "./carried-edits";
// Owns the Monaco editor lifecycle and diff/review orchestration on App's behalf. Drives the editor host +
// inline-diff layer (editor-host.ts / inline-diff.ts).

import type * as monaco from "monaco-editor";
import { createSignal } from "solid-js";
import {
  type ClientSession,
  isBrowserHostedShell,
  isSelected,
  log,
  onSelectedSession,
  registerSessionFeature,
} from "../bridge";
import { evaluateWhen } from "../commands/context";
import { LinkDroppedError } from "../messaging/message-bus";
import { notifyReloadRequired } from "../notify/notify";
import { dismissSplash } from "../splash";
import { mark } from "../startup-timing";
// Type-only (erased at build): the symbol query surface's monaco glue is dynamically imported in start(), so it
// stays in the lazily loaded editor chunk rather than the first-paint entry chunk.
import type { SymbolActions } from "../symbols/symbol-match";
import type { CommentProse } from "./comment-prose";
import {
  editorContexts,
  type TextEditorConnection,
  type TextEditorMenuHandler,
} from "./editor-context";
import type { EditorHost } from "./editor-host";
import { createEditorNavigation } from "./editor-navigation";
import { createEditorSymbols, noEditorSymbols } from "./editor-symbols";
import { samePath } from "./fs-path";
import type {
  HunkRevert,
  HunkUnkeep,
  InlineDiff,
  InlineDiffOptions,
  ReviewScopeState,
} from "./inline-diff";
import type { NavLocation, TextLocation } from "./nav-history";
import { createPreviewDocument, type PreviewDocument } from "./preview/preview-document";
import {
  focusedBlockEditor,
  onPreviewPanesChanged,
  previewReviewFor,
} from "./preview/preview-panes";
import { reviewHistoryHandlers } from "./review/review-history-handlers";
import { createTabActions, type TabActions } from "./tab-actions";
import { type AgentCardKind, isFileTab, REVIEW_TAB_KEY, type TabKind, tabKind } from "./tab-entry";
import { focusTabContent, isAbortError, type TabOwner, type TabPresenter } from "./tab-owner";
import { setViewMode, showForReview } from "./view-mode-store";

export type { TabActions } from "./tab-actions";

import { removeAgentPlan, setAgentPlan } from "./plan/plan-store";
import { REVEAL_SCROLL } from "./reveal-scroll";
import type { ReviewChaptersState, ReviewOrder } from "./review/review-chapters";
import {
  canCloseReview,
  createReviewStore,
  FULL_CONTEXT,
  isFullContext,
  isFullyAccepted,
  isPending,
  type LineSpan,
  type ReviewChange,
  type ReviewFile,
  type ReviewFileDiff,
  type ReviewFileView,
  type ReviewHistory,
  type ReviewOverview,
  type ReviewTest,
  type ReviewWalk,
} from "./review/review-store";
import { createReviewTexts, type ReviewDiffTexts } from "./review/review-texts";
import { reviewItems } from "./review-items/review-items";
import type { ReviseMarks, ReviseRegion } from "./revise-marks";
import {
  type ActivateResult,
  activateTabFor,
  activePathFor,
  activeTabFor,
  captureReviewFor,
  captureViewStateFor,
  closeTabFor,
  convertScratchFor,
  dropReviewTabFor,
  editorSnapshotFor,
  flushEditorSessionFor,
  onEditorSessionChanged,
  onHostEditorEdit,
  openTabFor,
  openTabsFor,
  tabOwnerFor,
} from "./session-store";
import type { EditorSession } from "./session-types";
import { SESSION_FILE_SCHEME, sessionUriHostPath } from "./session-uri-owner";

// Only a genuine hang trips this, never a slow cold start: the editor chunk (~750KB of Monaco + workers) plus
// vscode-services init can legitimately run tens of seconds on a loaded machine or across the remote worker hop
// (browser → Runner → worker). 15s misfired there — a slow-but-successful boot got killed and `data-ready` never
// stamped — so it's set well above any real cold start while still bounding an init that truly never settles.
const EDITOR_INIT_MS = 60_000;

export interface EditorControllerDeps {
  /** Captures an activation's claim to focus before its presenter starts restoring. */
  captureFocus: (session: ClientSession) => (focus: () => void) => void;
  /** Surface a debounced save that failed to reach disk. */
  onSaveError: (message: string) => void;
  /** Surface a file that couldn't be opened (read), so a failed open errors loudly instead of a blank tab. */
  onOpenError: (message: string) => void;
  /** Report the file the editor is showing so the browser / title bar can track it. */
  onCurrentFileChanged: (path: string | null) => void;
  /** Reveal an accepted foreground editor destination in the app's active presentation. */
  onDestinationActivated: () => void;
  /** The pane fullscreen shows alone; null outside fullscreen. */
  fullscreenPane: () => string | null;
  /** Show and focus a pane that Back/Forward returned to. */
  showPane: (kind: string) => void;
  /** Present a menu for the exact editor connection that received the context-menu event. */
  onEditorContextMenu: TextEditorMenuHandler;
  /** Confirm discarding unsaved scratch buffers about to be closed (`names`); the single close-path guard. */
  confirmDiscard: (names: string[]) => Promise<boolean>;
  /** Confirm a destructive review action (Revert file / Revert all). Resolves true to proceed. */
  confirm: (options: { title: string; body: string; confirmLabel: string }) => Promise<boolean>;
  /** Prompt in-app for a scratch buffer's save name on a browser-served host (no native Save-As dialog);
   * resolves the chosen workspace-relative name, or null if cancelled. */
  promptScratchName: (suggestedName: string) => Promise<string | null>;
  /** Ask what to do to the selected lines; resolves the instruction, or null if cancelled. */
  promptRevision: (lineCount: number) => Promise<string | null>;
}

/**
 * Why the editor pane is being given a destination — the wire value the host stamps on every open it pushes.
 * Navigation focuses the editor pane; passive reveal and restoration preserve the current pane.
 */
type EditorOpenIntent = "navigation" | "reveal" | "restore" | "background";

/** Where the review tab opens: a line of one of its files, or a scroll offset. */
interface ReviewPlacement {
  location: TextLocation | null;
  scrollTop: number;
}

interface DiffProposal {
  id: string;
  path: string;
  tabName: string;
  original: string;
  proposed: string;
}

interface SessionProposal extends DiffProposal {
  addedTab: boolean;
  priorActive: string | null;
}

/** Back/forward navigation through visited locations, exposed to the Go Back / Go Forward commands. */
export interface NavActions {
  /** Record where `session` is now. */
  capture(session: ClientSession): void;
  /** Go to the previous location; false when there's nothing behind (so the keybinding falls through). */
  back(session: ClientSession): boolean;
  /** Go to the next location; false when there's nothing ahead. */
  forward(session: ClientSession): boolean;
  /** Whether `session` has a previous location (reactive). */
  canBack(session: ClientSession): boolean;
  /** Whether `session` has a next location (reactive). */
  canForward(session: ClientSession): boolean;
}

export interface EditorController {
  /** Revise the selected lines: prompt for an instruction, then hand the region to the host. */
  reviseSelection(connection: TextEditorConnection, selection: monaco.Selection): void;
  /** Loads the editor chunk and brings up the editor in `container`; fades the splash when settled. */
  start(container: HTMLElement): void;
  /**
   * Opens a file in `session`, replaying once the editor chunk has loaded (last wins).
   * `line` reveals that line; `undefined` means no target, so an already-open tab keeps the user's position.
   */
  openFile(session: ClientSession, path: string, line: number | undefined): void;
  /** Reveals a file in `session`'s preview tab (a review surfacing its first file). */
  revealFile(session: ClientSession, path: string, line: number | undefined): void;
  /**
   * Opens one of `session`'s agent cards, background tasks or scripts as a read-only, live tab; a background open never
   * takes the editor from what the user is doing in it.
   */
  openAgentTab(
    session: ClientSession,
    kind: AgentCardKind | "task" | "script" | "findings",
    path: string,
    intent: "navigation" | "background",
  ): void;
  /** Focuses `session`'s active tab (for focus-pane). */
  focusEditor(session: ClientSession): void;
  /**
   * Opens a find-in-files hit in the preview tab, landing the cursor at line:column. `focus: false` reveals
   * without stealing focus — the panel's live preview while arrowing through results.
   */
  openMatch(
    session: ClientSession,
    path: string,
    line: number,
    column: number,
    focus: boolean,
  ): void;
  /** New File: asks the host to create a scratch buffer, which comes back as an open-file with `scratch`. */
  newFile(session: ClientSession): void;
  /** Save the active editor: a scratch buffer prompts for a name; a real file is already autosaved. */
  save(tab: TabOwner): boolean;
  /**
   * Flushes every dirty working copy to the active backend and resolves once they land — called before a
   * cross-backend session switch so edits persist on their own host. Resolves immediately when unmounted.
   */
  flushDirty(): Promise<void>;
  /** Flushes one exact session's editor state and dirty working copies before its backend is torn down. */
  flushSession(session: ClientSession): Promise<void>;
  /** Saves one file's pending edits, then runs `send`; a failed save is reported as blocking `action`. */
  afterFlush(session: ClientSession, path: string, action: string, send: () => void): void;
  /** Open the review where it was, or a specific file when a path is supplied. */
  openReview(session: ClientSession, path: string | undefined, line: number | undefined): boolean;
  /** Open the review at its session overview, with no file selected. */
  showReviewOverview(session: ClientSession): boolean;
  /**
   * Whether the user left `from`, the tab active when a review was asked for, or is choosing something in the omnibar
   * or a dialog: their own navigation is newer, so it wins over showing the review.
   */
  userMovedOn(session: ClientSession, from: string | null): boolean;
  /** The active file's current working-copy text (reactive), for the Preview overlay; "" when none. */
  activeContent(): string;
  /** Whether an inline openDiff review is showing (reactive), so Preview suspends rather than hiding it. */
  reviewActive(): boolean;
  /** How many files are pending post-turn review (reactive), so the empty-state pane can surface a review cue
   * when no file is open. */
  parkedReviewCount(): number;
  readonly hostReady: Promise<EditorHost>;
  filePresenter(
    tab: TabOwner,
    content: () => HTMLElement | undefined,
    placed: (line: number | undefined) => void,
  ): Omit<TabPresenter, "signal">;
  /** The tab's own working copy, for Preview's in-place block edits. */
  previewDocument(tab: TabOwner): PreviewDocument;
  captureTab(tab: TabOwner): void;
  readonly review: {
    scope: ReviewScopeState;
    canClose(): boolean;
    overview(): ReviewOverview;
    overviewFor(session: ClientSession): ReviewOverview;
    configureDiff(
      tab: TabOwner,
      inline: InlineDiff,
      uri: string,
      diff: ReviewFileDiff,
      walk: ReviewWalk,
      fail: (error: unknown) => void,
    ): void;
    toggleFileCollapsed(session: ClientSession, path: string | undefined): boolean;
    setFileCollapsed(session: ClientSession, path: string, collapsed: boolean): void;
    setSectionCollapsed(session: ClientSession, section: string, collapsed: boolean): void;
    /** Shows every unchanged line of the file, or collapses them back when it already shows them all. */
    toggleFileContext(session: ClientSession, path: string | undefined): boolean;
    revealFileContext(session: ClientSession, path: string, span: LineSpan): void;
    /** Opens every test of the file when any is closed, or closes them all. */
    toggleFileTests(session: ClientSession, path: string | undefined): boolean;
    setFileTests(session: ClientSession, path: string, tests: readonly ReviewTest[]): void;
    revert(session: ClientSession): boolean;
    keepFile(session: ClientSession, path: string | undefined): boolean;
    /** Asks the host for `order`, showing a plan that was waiting for the reader. */
    setOrder(session: ClientSession, order: ReviewOrder): boolean;
    /** Keeps every pending file of chapter `id`; false when it has none. */
    keepChapter(session: ClientSession, id: number): boolean;
    /** Puts the chapter holding `path` on screen in One Chapter order. */
    showChapter(session: ClientSession, path: string): void;
    /** The reader scrolled; a plan still being made waits for them. */
    noteScroll(session: ClientSession): void;
    revertFile(session: ClientSession, path: string | undefined): boolean;
    close(session: ClientSession): boolean;
    keepAll(session: ClientSession): boolean;
    revertAll(session: ClientSession): boolean;
    undoKeep(session: ClientSession): boolean;
    undoRevert(session: ClientSession): boolean;
    redo(session: ClientSession): boolean;
    /** Which review view the session's active tab shows (reactive). */
    view(session: ClientSession): ReviewView | undefined;
    /** Opens the unified review, or flips between it and file review at the current change. */
    switchView(session: ClientSession): boolean;
  };
  readonly tabs: TabActions;
  readonly nav: NavActions;
  /** The omnibar's Go-to-Symbol surface: query document/workspace symbols and live-preview/commit the jump. */
  readonly symbols: (session: ClientSession | null) => SymbolActions;
  dispose(): void;
}

/** The unified review of every file, or file review of one review file. */
export type ReviewView = "all" | "file";

export function createEditorController(deps: EditorControllerDeps): EditorController {
  // host + inlineDiff are set once the editor chunk loads and the editor is created (see start).
  let host: EditorHost | undefined;
  let inlineDiff: InlineDiff | undefined;
  const reviewScope: ReviewScopeState = { current: "change" };
  let commentProse: CommentProse | undefined;
  let reviseMarks: ReviseMarks | undefined;
  let initTimer: number | undefined;
  let disposing = false;
  let resolveEditorHost!: (created: EditorHost) => void;
  let rejectEditorHost!: (error: unknown) => void;
  const editorHostReady = new Promise<EditorHost>((resolve, reject) => {
    resolveEditorHost = resolve;
    rejectEditorHost = reject;
  });
  // Startup reports a failed load. Drafts remain stored until an editor is available.
  const editorForDrafts = editorHostReady.catch(() => undefined);
  const editorSessions = new Set<ClientSession>();
  const pendingReconciliations = new Set<ClientSession>();
  const pendingActivations = new WeakMap<ClientSession, Promise<unknown>>();
  // Disposables for the content/model listeners that feed activeContent (the live Preview text).
  let contentSubs: { dispose(): void }[] = [];
  let previewReviewSub: (() => void) | undefined;
  let editorMounted = false;
  const reviews = createReviewStore(captureReviewFor);
  const reviewTexts = createReviewTexts((session, path, revision) =>
    session
      .feature("review")
      .request<{ text: string | null }, { path: string; revision: string }>("text", {
        path,
        revision,
      })
      .then(({ text }) => text),
  );
  // The single point review texts reach rendering: a resolution for a diff a newer push replaced is dropped, and so
  // is a fetch a dropped link cut off, since the reconnect re-sends the review state.
  const withReviewTexts = (
    session: ClientSession,
    diff: ReviewFileDiff,
    apply: (texts: ReviewDiffTexts) => void,
    fail: (error: unknown) => void,
  ): void => {
    reviewTexts.resolve(session, diff).then(
      (texts) => {
        if (texts !== null && reviews.diffFor(session, diff.path) === diff) apply(texts);
      },
      (error: unknown) => {
        if (!(error instanceof LinkDroppedError)) fail(error);
      },
    );
  };
  const reviewProposals = new WeakMap<ClientSession, SessionProposal>();
  const reconcileOpenFiles = (session: ClientSession): void => {
    host?.reconcileSession(
      session,
      openTabsFor(session)
        .filter(isFileTab)
        .map((tab) => tab.path),
    );
  };
  const scheduleReconciliation = (session: ClientSession): void => {
    if (pendingReconciliations.has(session)) {
      return;
    }
    pendingReconciliations.add(session);
    queueMicrotask(() => {
      pendingReconciliations.delete(session);
      if (
        !disposing &&
        editorSessions.has(session) &&
        pendingActivations.get(session) === undefined
      ) {
        reconcileOpenFiles(session);
      }
    });
  };
  const trackActivation = <T>(
    session: ClientSession,
    signal: AbortSignal,
    activation: Promise<T>,
  ): Promise<T> => {
    pendingActivations.set(session, activation);
    const settled = (): void => {
      signal.removeEventListener("abort", settled);
      if (pendingActivations.get(session) === activation) {
        pendingActivations.delete(session);
        scheduleReconciliation(session);
      }
    };
    if (signal.aborted) settled();
    else signal.addEventListener("abort", settled, { once: true });
    void activation.then(settled, settled);
    return activation;
  };
  // Reports its own failure as "Couldn't <action>"; an activation superseded by a newer one is not a failure.
  // Review state draws the whole session, so it renders whatever the activation's outcome.
  const rebindSession = async (session: ClientSession, action: string): Promise<void> => {
    if (host === undefined || !isSelected(session)) return;
    clearPresentedProposal();
    host.clear();
    const path = activePathFor(session);
    const result = path === null ? null : activateTabFor(session, path);
    if (result !== null) {
      result.placement = { ...result.placement, focus: false };
      try {
        await applyActive(session, result);
      } catch (error) {
        if (!isAbortError(error)) {
          const message = `Couldn't ${action}: ${String(error)}`;
          log("error", message);
          deps.onOpenError(message);
        }
      }
    }
    if (isSelected(session)) renderReviewState(session);
  };
  // The active file's working-copy text, kept live off the editor model so Preview renders edits/reloads.
  const [activeContent, setActiveContent] = createSignal("");
  // Whether an inline openDiff review currently occupies the editor, so the Preview overlay suspends over it.
  const [reviewActive, setReviewActive] = createSignal(false);
  // The openDiff under inline review (at most one live, since openDiff blocks). `reviewUri` keys the transient
  // review model the inline diff is rendered over.
  let activeReview:
    | {
        session: ClientSession;
        id: string;
        path: string;
        original: string;
        reviewUri: string | undefined;
        // Tab opened purely to show the proposal; on reject, drop it and return to `priorActive`.
        addedTab: boolean;
        // Tab active before the review, restored if an `addedTab` is dropped on reject/cancel.
        priorActive: string | null;
      }
    | undefined;

  const captureLocation = (tab: TabOwner): NavLocation | undefined => {
    const presenter = tab.presentation;
    if (presenter === undefined) return undefined;
    const view = presenter.capture();
    captureViewStateFor(tab.session, tab.entry.path, view.state);
    return { tab: { path: tab.entry.path, kind: tabKind(tab.entry) }, view };
  };
  const filePresenter = (
    tab: TabOwner,
    content: () => HTMLElement | undefined,
    placed: (line: number | undefined) => void,
  ): Omit<TabPresenter, "signal"> => ({
    text: content() === undefined,
    capture: () => {
      const connection = editorContexts.forTab(tab);
      const text = connection?.capture() ?? null;
      return {
        state: text?.viewState ?? tab.entry.viewState,
        text: content() === undefined ? text : null,
      };
    },
    restore: async (placement, signal) => {
      const editorHost = await editorHostReady;
      signal.throwIfAborted();
      if (activeReview?.session === tab.session && samePath(activeReview.path, tab.entry.path))
        return;
      const shown = await editorHost.show(tab.session, tab.entry.path, placement, signal);
      if (shown.kind === "failed") {
        rollbackFailedOpen(tab.session, tab.entry.path);
        throw new Error("The file could not be opened.");
      }
      if (shown.kind === "superseded")
        throw new DOMException("Tab activation cancelled", "AbortError");
      placed(shown.line);
    },
    focus: () => {
      const element = content();
      if (element === undefined) {
        inlineDiff?.refreshPresentation();
        editorContexts.forTab(tab)?.editor.focus();
      } else focusTabContent(element);
    },
    // An open preview block keeps the review keys for its own typing.
    actions: () => (focusedBlockEditor()?.editing ? undefined : inlineDiff?.captureActions()),
  });
  const applyActive = (
    session: ClientSession,
    result: ActivateResult,
  ): Promise<TextEditorConnection | undefined> => {
    if (!isSelected(session)) return Promise.resolve(undefined);
    const tab = tabOwnerFor(session, result.path);
    if (tab === undefined) return Promise.resolve(undefined);
    deps.onCurrentFileChanged(isFileTab(tab.entry) ? tab.entry.path : null);
    const signal = navigation.signal(session);
    const focus = !("focus" in result.placement) || result.placement.focus !== false;
    const completeFocus = focus ? deps.captureFocus(session) : undefined;
    return trackActivation(
      session,
      signal,
      (async () => {
        const presenter = await tab.wait(signal);
        const validity = AbortSignal.any([signal, presenter.signal]);
        validity.throwIfAborted();
        const focusPresenter = () => {
          if (!evaluateWhen("omnibarOpen")) completeFocus?.(() => presenter.focus());
        };
        // A mounted preview owns focus before Monaco replaces the input beneath it.
        if (!presenter.text) focusPresenter();
        await presenter.restore(result.placement, validity);
        validity.throwIfAborted();
        // The review bar belongs to the editor only while the tab shows it.
        inlineDiff?.refreshPresentation();
        const location = captureLocation(tab);
        if (location !== undefined) navigation.record(session, location);
        if (presenter.text) focusPresenter();
        return editorContexts.forTab(tab);
      })(),
    );
  };

  const presentTab = (session: ClientSession, result: ActivateResult): void => {
    void applyActive(session, result).catch((error: unknown) => {
      if (!isAbortError(error)) deps.onOpenError(`Couldn't open the tab: ${String(error)}`);
    });
  };

  // Drop a tab whose open failed (no working copy to release) and, if it was active, switch to its neighbor. A
  // cascade is fine: an unreadable neighbor rolls back in turn until a readable tab or empty pane is reached.
  const rollbackFailedOpen = (session: ClientSession, path: string): void => {
    const wasActive = activePathFor(session);
    const result = closeTabFor(session, path);
    if (result === null) {
      return;
    }
    if (path === wasActive) {
      applyOrClear(session, result.next);
    }
  };

  const focusEditorSurface = (session: ClientSession): void =>
    activeTabFor(session)?.presentation?.focus();

  // A background open never takes the keyboard: it shows its tab unfocused, or only adds it beside an editor the
  // user is typing in.
  const backgroundOpen = (session: ClientSession, intent: EditorOpenIntent) =>
    intent !== "background"
      ? {}
      : isSelected(session) && evaluateWhen("editorFocused")
        ? { activate: false }
        : { focus: false };

  const typingIn = (session: ClientSession, path: string): boolean =>
    isSelected(session) && activePathFor(session) === path && evaluateWhen("editorFocused");

  const activateDestinationFor = (session: ClientSession, intent: EditorOpenIntent): boolean => {
    if (!isSelected(session)) return false;
    if (intent === "background") return !evaluateWhen("editorFocused");
    if (intent !== "restore") navigation.depart(session);
    deps.onDestinationActivated();
    return true;
  };

  const openFileFor = (
    session: ClientSession,
    path: string,
    anchor: FileAnchor,
    preview: boolean,
    scratch: boolean,
    intent: EditorOpenIntent,
  ): void => {
    const options = backgroundOpen(session, intent);
    const foreground = activateDestinationFor(session, intent);
    const result = openTabFor(session, path, {
      ...(anchor === undefined
        ? {}
        : typeof anchor === "string"
          ? { fragment: anchor }
          : { line: anchor }),
      ...options,
      preview,
      scratch,
    });
    if (foreground) {
      presentTab(session, result);
    }
  };

  // The document/workspace symbol query surface (monaco glue), captured once the editor chunk loads in start().
  const navigateFrom = async (
    source: TextEditorConnection,
    path: string,
    selection: monaco.IRange | undefined,
    preview: boolean,
    target: "source" | "file",
    origin: TextLocation | undefined,
  ): Promise<TextEditorConnection | undefined> => {
    if (!editorContexts.displayed(source) || !isSelected(source.session)) return undefined;
    const { session } = source;
    if (origin !== undefined) source.restore(origin);
    navigation.depart(session);
    if (
      origin !== undefined &&
      samePath(origin.path, path) &&
      (target === "source" || isFileTab(source.tab.entry))
    ) {
      if (selection !== undefined) {
        source.editor.setSelection(selection);
        source.editor.revealRangeInCenterIfOutsideViewport(selection, REVEAL_SCROLL);
      }
      source.editor.focus();
      const location = captureLocation(source.tab);
      if (location !== undefined) navigation.push(session, location);
      return source;
    }
    deps.onDestinationActivated();
    const result = openTabFor(session, path, { preview });
    result.placement = selection === undefined ? { line: 1 } : { selection };
    const destination = await applyActive(session, result);
    return destination;
  };
  const symbols = (session: ClientSession | null): SymbolActions => {
    const connection = session === null ? undefined : editorContexts.get(session);
    const origin = connection?.capture();
    if (connection === undefined || origin === undefined) return noEditorSymbols;
    return createEditorSymbols({
      connection,
      origin,
      suspendHistory: () => navHistoryFor(connection.session).suspend(),
      commit: (origin, symbol) => {
        void navigateFrom(connection, symbol.path, symbol.range, false, "source", origin);
      },
    });
  };

  const [navRevision, setNavRevision] = createSignal(0);
  // Fullscreen shows `pane` in place of an editor tab; a tab in the fullscreen editor is its own location.
  const standsIn = (session: ClientSession, pane: string): boolean =>
    deps.fullscreenPane() !== null && (pane !== "editor" || activeTabFor(session) === undefined);
  const navigation = createEditorNavigation({
    pane: (session) => {
      const pane = isSelected(session) ? deps.fullscreenPane() : null;
      return pane !== null && standsIn(session, pane) ? pane : null;
    },
    reachable: (session, location) => !("pane" in location) || standsIn(session, location.pane),
    capture: (session) => {
      const tab = activeTabFor(session);
      return !isSelected(session) || tab === undefined ? undefined : captureLocation(tab);
    },
    restore: async (session, location, signal) => {
      signal.throwIfAborted();
      if (!isSelected(session)) throw new DOMException("Editor view detached", "AbortError");
      if ("pane" in location) {
        deps.showPane(location.pane);
        return;
      }
      activateDestinationFor(session, "restore");
      const result = openTabFor(session, location.tab.path, { kind: tabKind(location.tab) });
      result.placement = { viewState: location.view.state };
      await applyActive(session, result);
      signal.throwIfAborted();
    },
    changed: () => setNavRevision((revision) => revision + 1),
    failed: (_session, error) =>
      deps.onOpenError(`Couldn't restore editor location: ${String(error)}`),
  });
  const navHistoryFor = navigation.history;
  const offEditorLocations = editorContexts.onChange((connection) => {
    const location = captureLocation(connection.tab);
    if (location !== undefined)
      navigation.schedule(connection.session, location, connection.signal);
  });

  // An overlay tab renders its owner's live state over the editor host; it holds no content of its own.
  const openOverlayTab = (
    session: ClientSession,
    kind: TabKind,
    path: string,
    intent: "navigation" | "background",
  ): void => {
    const options = backgroundOpen(session, intent);
    const foreground = activateDestinationFor(session, intent);
    const result = openTabFor(session, path, { kind, ...options });
    if (foreground) presentTab(session, result);
  };

  // Switch the editor off a closing tab before its working copy is released, else clear to an empty pane.
  const applyOrClear = (session: ClientSession, next: ActivateResult | null): void => {
    if (!isSelected(session)) {
      return;
    }
    if (next !== null) {
      presentTab(session, next);
    } else {
      host?.clear();
      deps.onCurrentFileChanged(null);
    }
  };

  const basename = (path: string): string => path.split(/[\\/]/).pop() ?? path;

  const tabs = createTabActions({
    depart: (session) => {
      activateDestinationFor(session, "navigation");
    },
    present: applyOrClear,
    capture: (tab) => {
      captureLocation(tab);
    },
    content: (tab) => host?.contentOf(tab.session, tab.entry.path) ?? "",
    release: (tab) => {
      if (!isFileTab(tab.entry)) return;
      host?.closeFile(tab.session, tab.entry.path, tab.entry.scratch === true);
      if (tab.entry.scratch)
        tab.session.feature("editor").publish("discardScratch", { path: tab.entry.path });
    },
    confirmDiscard: deps.confirmDiscard,
  });

  const resolveReview = (keep: boolean): void => {
    const review = activeReview;
    if (review === undefined) {
      return;
    }
    activeReview = undefined;
    setReviewActive(false);
    // endReview returns the proposal's final content (which Claude writes to disk on keep) and restores the
    // editor off the transient review model. The review never dirtied the working copy.
    const finalContents = host?.endReview(review.session, review.path, keep, review.original) ?? "";
    if (review.reviewUri !== undefined) {
      inlineDiff?.clearByUri(review.reviewUri);
    }
    // A rejected proposal whose tab was opened just to review it: drop it and fall back to the previously
    // active tab (a store-only fixup; endReview already restored the editor). A kept file stays open.
    if (!keep && review.addedTab) {
      dropReviewTabFor(review.session, review.path, review.priorActive);
    }
    reviewProposals.delete(review.session);
    if (isSelected(review.session)) {
      deps.onCurrentFileChanged(activePathFor(review.session));
    }
    review.session.feature("editor").publish("resolveDiff", {
      id: review.id,
      kept: keep,
      finalContents: keep ? finalContents : "",
    });
  };

  // Brings up the editor, holding the splash until a deterministic outcome — editor ready or a real failure
  // (chunk load, crash, or an init that never settles within EDITOR_INIT_MS) — so the reveal shows a settled UI.
  const start = (container: HTMLElement): void => {
    const hasDiffForUri = (uri: string) => inlineDiff?.hasDiffForUri(uri) ?? false;
    const editorReady = import("./editor-host").then(({ createEditorHost }) =>
      createEditorHost(
        container,
        hasDiffForUri,
        deps.onSaveError,
        deps.onOpenError,
        ({ path, selection, source }) =>
          navigateFrom(source, path, selection, true, "file", source.capture()),
      ),
    );
    const initDeadline = new Promise<never>((_, reject) => {
      initTimer = window.setTimeout(
        () => reject(new Error(`editor init did not settle within ${EDITOR_INIT_MS}ms`)),
        EDITOR_INIT_MS,
      );
    });
    void Promise.race([editorReady, initDeadline])
      .then(async (created) => {
        host = created;
        for (const session of editorSessions) {
          reconcileOpenFiles(session);
        }
        window.addEventListener("pagehide", () => {
          for (const session of editorSessions) {
            if (sessionNeedsReload(session)) {
              created.carryEdits(session);
            }
          }
        });
        // inline-diff + comment-prose pull Monaco; import them here (the chunk is already loaded by the
        // editor host above) so they stay off the first-paint entry chunk.
        const [diff, prose, marks] = await Promise.all([
          import("./inline-diff"),
          import("./comment-prose"),
          import("./revise-marks"),
        ]);
        const activePreviewReview = () =>
          previewReviewFor(created.editor.getModel()?.uri.toString());
        // A rendered view with no change review of its own (HTML, SVG) shows the diff in Source; true if it did.
        const showUnderPreviewSource = (): boolean => {
          const connection = editorContexts.fromEditor(created.editor);
          if (connection === undefined || connection.tab.presentation?.text !== false) return false;
          setViewMode(connection.session, connection.tab.entry.path, "source");
          return true;
        };
        // A rendered preview reviewing this model counts as showing it; a card tab over the editor doesn't.
        const shown = (): boolean => {
          const connection = editorContexts.fromEditor(created.editor);
          return (
            connection !== undefined &&
            (editorContexts.displayed(connection) || activePreviewReview() !== undefined)
          );
        };
        inlineDiff = diff.createInlineDiff(created.editor, {
          scope: reviewScope,
          active: shown,
          toolbarHost: () => (shown() ? created.editor.getDomNode() : null),
          revealLine: (line) => {
            if (activePreviewReview()?.revealLine(line)) return;
            showUnderPreviewSource();
            created.editor.revealLineInCenter(line, REVEAL_SCROLL);
          },
          focus: () => {
            const preview = activePreviewReview();
            if (preview === undefined) created.editor.focus();
            else preview.focus();
          },
          // The editor under a reviewing preview isn't on screen, so its cursor alone is the review position.
          reviewLine: () =>
            activePreviewReview() === undefined
              ? diff.inlineReviewLine(created.editor)
              : (created.editor.getPosition()?.lineNumber ?? 1),
          // A rendered preview reviews whole blocks; Source reviews the line hunks.
          changes: (markers, original, model) =>
            previewReviewFor(model.uri.toString())?.group(markers, original, model) ??
            markers.hunks,
          confirmTarget: (hunk) => {
            const preview = activePreviewReview();
            return preview === undefined ? !showUnderPreviewSource() : preview.confirmTarget(hunk);
          },
          prepareGeometry: () => {},
          cleared: () => activePreviewReview()?.clear(),
          toolbarItems: () => activePreviewReview()?.toolbarItems() ?? [],
          painted: () => {},
          updateGeometry: (change) => change(),
        });
        previewReviewSub = onPreviewPanesChanged(() => inlineDiff?.regroup());
        // Track the active model's text so the Preview overlay renders live (edits, Claude writes, reloads).
        const syncContent = (): void => {
          setActiveContent(created.editor.getModel()?.getValue() ?? "");
        };
        contentSubs = [
          created.editor.onDidChangeModelContent(() => syncContent()),
          created.editor.onDidChangeModel(() => {
            syncContent();
          }),
        ];
        syncContent();
        // Suspended over a model with a live inline diff so a collapsed comment never hides a changed line.
        commentProse = prose.createCommentProse(created.editor, { isBlocked: hasDiffForUri });
        reviseMarks = marks.sharedReviseMarks;
        resolveEditorHost(created);
        container.setAttribute("data-ready", "true");
        editorMounted = true;
        const session = presentedSession;
        if (session !== null && !pendingActivations.has(session)) {
          await rebindSession(session, "restore the editor session");
        } else if (session !== null) {
          renderReviewState(session);
        }
        // Reflect whatever file the editor ended up showing (replayed pending-open or hot-reload restore).
        const model = created.editor.getModel();
        if (model !== null && model.uri.scheme === SESSION_FILE_SCHEME) {
          deps.onCurrentFileChanged(sessionUriHostPath(model.uri));
        }
        mark("editor-ready");
      })
      .catch((error: unknown) => {
        rejectEditorHost(error);
        log("error", `editor init failed: ${String(error)}`);
        // The pane is now dead (host stays undefined, every openFile silently queues), so tell the user
        // rather than leave a blank editor that swallows clicks.
        notifyReloadRequired("The editor failed to load. Reload to try again.");
      })
      .finally(() => {
        window.clearTimeout(initTimer);
        dismissSplash();
      });
  };

  // Open a review file on its first change as a preview tab (so ← / → reuses one tab).
  const openReviewFile = (session: ClientSession, file: ReviewFile, line: number): void => {
    if (!isSelected(session)) {
      return;
    }
    if (!file.currentExists) {
      showUnifiedReview(session, { location: { path: file.path, line }, scrollTop: 0 });
      return;
    }
    showReviewFile(session, file.path, line);
  };

  const showReviewFile = (session: ClientSession, path: string, line: number): void => {
    if (isSelected(session)) navigation.depart(session);
    showForReview(session, path);
    openFileFor(session, path, line, true, false, "navigation");
  };

  const reviewFileView = (
    session: ClientSession,
    path: string | undefined,
  ): ReviewFileView | undefined =>
    path === undefined
      ? undefined
      : reviews.overviewFor(session).files[reviews.position(session, path)];

  // Without a view state the review opens where it was.
  const showUnifiedReview = (
    session: ClientSession,
    viewState: ReviewPlacement | null,
  ): boolean => {
    if (!activateDestinationFor(session, "navigation")) return false;
    const result = openTabFor(session, REVIEW_TAB_KEY, { kind: "review" });
    if (viewState !== null) result.placement = { viewState };
    presentTab(session, result);
    return true;
  };

  const choosing = (): boolean => !evaluateWhen("!omnibarOpen && !modalOpen");
  const userMovedOn = (session: ClientSession, from: string | null): boolean =>
    activePathFor(session) !== from || choosing();

  // The tab active when the agent asked for a review, until that review opens.
  const reviewAskedFrom = new WeakMap<ClientSession, string | null>();

  // The host opened the review for the agent: it waits in a session off screen, or beside what the user went to.
  const receiveReview = (session: ClientSession, viewState: ReviewPlacement | null): void => {
    const from = reviewAskedFrom.get(session);
    reviewAskedFrom.delete(session);
    const viewed = isSelected(session);
    if (viewed && !userMovedOn(session, from === undefined ? activePathFor(session) : from)) {
      showUnifiedReview(session, viewState);
      return;
    }
    openTabFor(session, REVIEW_TAB_KEY, { kind: "review", activate: !viewed });
    if (viewState !== null) captureViewStateFor(session, REVIEW_TAB_KEY, viewState);
  };

  // As receiveReview, for one changed file.
  const receiveReviewFile = (session: ClientSession, path: string, line: number): void => {
    if (!isSelected(session) || !choosing()) {
      showReviewFile(session, path, line);
      return;
    }
    showForReview(session, path);
    openTabFor(session, path, { line, preview: true, activate: false });
  };

  const openReview = (
    session: ClientSession,
    path: string | undefined,
    line: number | undefined,
  ): boolean => {
    if (!isSelected(session)) {
      return false;
    }
    if (path === undefined) {
      return showUnifiedReview(session, null);
    }
    const view = reviewFileView(session, path);
    if (view === undefined) {
      return false;
    }
    const file = view.summary();
    openReviewFile(session, file, line ?? file.line);
    return true;
  };

  const reviewView = (session: ClientSession): ReviewView | undefined => {
    const tab = activeTabFor(session);
    if (tab === undefined) return undefined;
    if (tabKind(tab.entry) === "review") return "all";
    return isFileTab(tab.entry) && reviewFileView(session, tab.entry.path) !== undefined
      ? "file"
      : undefined;
  };

  const switchReviewView = (session: ClientSession): boolean => {
    const view = reviewView(session);
    const text = activeTabFor(session)?.presentation?.capture().text;
    const here = text == null ? null : { path: text.path, line: text.line };
    if (view !== "all")
      return showUnifiedReview(
        session,
        view === "file" && here !== null ? { location: here, scrollTop: 0 } : null,
      );
    const target = here ?? reviews.board(session).files[0]?.summary();
    if (target === undefined) return false;
    if (reviewFileView(session, target.path)?.summary().currentExists === false) {
      deps.onOpenError(`${target.path} was deleted, so it has no file review.`);
      return false;
    }
    return openReview(session, target.path, target.line);
  };

  // Monotonic revision of the published review set.
  let reviewRev = 0;
  let presentedReviewSession: ClientSession | null = null;
  // Reflect the review set onto the inline-diff's parked navigator: it surfaces (parked at "change 0", editor
  // untouched) whenever files are pending and none is in view, so review is visible the moment changes land —
  // stepping in (a nav key) opens the first change. Called wherever the review board changes.
  const updateParkedReview = (session: ClientSession | null): void => {
    const state = session === null ? null : reviews.board(session);
    const files = state?.files.map((file) => file.summary()) ?? [];
    // Publish the live review-walk set for e2e / diagnostics (read-only) — a failed PR-switch test attaches
    // exactly which files the navigator holds, so a leaked cross-PR mix is visible without walking it. `rev`
    // is a monotonic counter bumped on every change so a test can detect quiescence exactly (poll-sampling
    // the file list alone can miss a fast bounce during a rapid switch storm's push drain).
    reviewRev += 1;
    window.__WEAVIE_REVIEW__ = {
      files: files.map((file) => file.path),
      label: state?.label ?? "",
      rev: reviewRev,
    };
    const stepIn = (): void => {
      const first = files[0];
      if (session !== null && first !== undefined) {
        revealReviewFile(session, first, first.line);
      }
    };
    inlineDiff?.setParkedReview(
      files.length > 0
        ? {
            fileCount: files.length,
            stepIn,
            nextFile: stepIn,
            prevFile: stepIn,
          }
        : undefined,
    );
  };

  const resetPresentedReview = (nextOwner: ClientSession | null): void => {
    presentedReviewSession = nextOwner;
    inlineDiff?.clearAll();
    inlineDiff?.setReviewHistory({
      canUndo: false,
      canUndoKeep: false,
      canUndoRevert: false,
      canRedo: false,
    });
    commentProse?.refresh();
  };

  const ownPresentedReview = (session: ClientSession): void => {
    if (presentedReviewSession !== session) {
      resetPresentedReview(session);
    }
  };

  const revealReviewFile = openReviewFile;

  // Reveal the next file (wrapping, on its first change) that still has something to review, skipping `fromPath`
  // and every fully-kept file; a file whose diff hasn't arrived yet counts as pending. False when none remains.
  const advanceToNextPendingFile = (
    session: ClientSession,
    fromPath: string,
    reveal: (file: ReviewFile, line: number) => void,
  ): boolean => {
    const files = reviews.board(session).files;
    const idx = reviews.position(session, fromPath);
    for (let step = 1; step <= files.length; step++) {
      const candidate = files[(idx + step) % files.length]!;
      const summary = candidate.summary();
      if (!samePath(summary.path, fromPath) && (!candidate.loaded() || candidate.pending())) {
        reveal(summary, summary.line);
        return true;
      }
    }
    return false;
  };

  // Flush the file's pending save, then run `send`, so a host action that reads the file never races a debounced
  // write. A failed flush means `send` would act on stale disk content, so it reports and aborts instead.
  const afterFlush = (
    session: ClientSession,
    path: string,
    action: string,
    send: () => void,
  ): void => {
    const flushed = host?.flush(session, path);
    if (flushed === undefined) {
      send();
      return;
    }
    flushed.then(send, (error: unknown) => {
      deps.onSaveError(`Couldn't save ${basename(path)} before ${action}: ${String(error)}`);
    });
  };

  // Keep just this hunk (the host advances its review baseline over it, no disk write) or revert it on disk; the
  // host re-emits the file's diff either way. Flush first so the host's guardText check sees the disk content the
  // web does, and name the baseline the hunk was diffed against: its range means nothing in any other, so the
  // host refuses the action once that baseline has moved on.
  const hunkAction = (
    session: ClientSession,
    diff: ReviewFileDiff,
    action: "keepHunk" | "revertHunk",
    hunk: HunkRevert,
  ): void => {
    afterFlush(session, diff.path, "changing the hunk", () =>
      session.feature("review").publish(action, {
        path: diff.path,
        baselineRevision: diff.baselineRevision,
        ...hunk,
      }),
    );
  };

  // Un-keep just this faded hunk: the host splices the accepted-anchor lines back into the review baseline, so it
  // returns to the bright pending band. No disk read (the guard is against Core's review baseline), so no flush.
  const unkeepHunk = (session: ClientSession, path: string, hunk: HunkUnkeep): void => {
    session.feature("review").publish("unkeepHunk", { path, ...hunk });
  };

  // Keep every change in one file: the host advances its review baseline to current, so the file leaves the
  // review set for good. No confirm — keeping is non-destructive.
  const keepFiles = (session: ClientSession, paths: string[]): void => {
    const send = (): void => session.feature("review").publish("keepFiles", { paths });
    const flushes = paths.flatMap((path) => host?.flush(session, path) ?? []);
    if (flushes.length === 0) send();
    else
      Promise.all(flushes).then(send, (error: unknown) =>
        deps.onSaveError(
          `Couldn't save ${paths.length === 1 ? basename(paths[0]!) : "the chapter's files"} before keeping: ${String(error)}`,
        ),
      );
  };
  const keepFile = (session: ClientSession, path: string): void => keepFiles(session, [path]);

  const pendingReviewFile = (
    session: ClientSession,
    path: string | undefined,
  ): ReviewFile | null => {
    const target = path;
    const file = reviews
      .board(session)
      .files.find(
        (candidate) => target !== undefined && samePath(candidate.summary().path, target),
      );
    const diff = file?.diff();
    return file === undefined || diff === null || diff === undefined || !isPending(diff)
      ? null
      : file.summary();
  };

  // Revert every change in one file to its turn baseline on disk, after a confirm (the host restores the file
  // wholesale and re-emits its now-empty diff + the trimmed review set).
  const revertFile = (session: ClientSession, path: string): void => {
    void deps
      .confirm({
        title: "Revert file?",
        body: `Discard all changes to "${basename(path)}" and restore it to before this turn? You can undo this afterward.`,
        confirmLabel: "Revert file",
      })
      .then((ok) => {
        if (ok) {
          afterFlush(session, path, "reverting it", () =>
            session.feature("review").publish("revertFile", { path }),
          );
        }
      });
  };

  // Revert the whole turn (revert all), after a confirm — the host reverts every touched file to its baseline.
  const revertAllFor = (session: ClientSession): void => {
    const count = reviews.board(session).files.length;
    void deps
      .confirm({
        title: "Revert all changes?",
        body: `Discard every change from this turn${count > 1 ? ` across ${count} files` : ""}? You can undo this afterward.`,
        confirmLabel: "Revert all",
      })
      .then((ok) => {
        if (ok) {
          session.feature("review").publish("revertAll", {});
        }
      });
  };

  const tryRevertAll = (session: ClientSession): boolean => {
    if (reviews.board(session).files.length === 0) {
      return false;
    }
    revertAllFor(session);
    return true;
  };

  const fileHistoryHandlers = (session: ClientSession) =>
    reviewHistoryHandlers(session, () => {
      const connection = host === undefined ? undefined : editorContexts.fromEditor(host.editor);
      const presentation = connection?.tab.presentation;
      return ({ path, line }) => {
        if (
          connection === undefined ||
          presentation?.signal.aborted ||
          !editorContexts.displayed(connection) ||
          !isSelected(session)
        )
          return;
        const file = reviewFileView(session, path);
        if (file !== undefined) openReviewFile(session, file.summary(), line);
      };
    });

  const runReviewHistory = (
    session: ClientSession,
    action: "onUndoKeep" | "onUndoRevert" | "onRedo",
  ): boolean => {
    const board = reviews.board(session);
    if (!canCloseReview(board) && !board.history.canUndo && !board.history.canRedo) {
      return false;
    }
    reviewHistoryHandlers(session, () => () => {})[action]();
    return true;
  };

  const clearPresentedProposal = (): void => {
    const review = activeReview;
    if (review === undefined) {
      return;
    }
    activeReview = undefined;
    setReviewActive(false);
    host?.endReview(review.session, review.path, false, review.original);
    if (review.reviewUri !== undefined) {
      inlineDiff?.clearByUri(review.reviewUri);
    }
  };

  const presentProposal = (session: ClientSession, proposal: SessionProposal): void => {
    const editorHost = host;
    if (editorHost === undefined || !isSelected(session)) {
      return;
    }
    if (activeReview?.session === session && activeReview.id === proposal.id) {
      setReviewActive(true);
      if (activeReview.reviewUri !== undefined) {
        inlineDiff?.setByUri(activeReview.reviewUri, {
          original: proposal.original,
          claudeVersion: proposal.proposed,
          mode: "review",
          onAccept: () => resolveReview(true),
          onReject: () => resolveReview(false),
        });
      }
      return;
    }

    clearPresentedProposal();
    const reviewUri = editorHost.beginReview(session, proposal.path, proposal.proposed, 1);
    activeReview = { session, reviewUri, ...proposal };
    setReviewActive(true);
    inlineDiff?.setByUri(reviewUri, {
      original: proposal.original,
      claudeVersion: proposal.proposed,
      mode: "review",
      onAccept: () => resolveReview(true),
      onReject: () => resolveReview(false),
    });
  };

  const appliedReviewOptions = (
    session: ClientSession,
    message: ReviewFileDiff,
    texts: ReviewDiffTexts,
    walk: ReviewWalk,
  ): InlineDiffOptions => {
    const state = reviews.board(session);
    const index = reviews.position(session, message.path);
    // Resolved when the user navigates, against the review as it is then.
    const step = (by: number): void => {
      const files = reviews.board(session).files;
      const from = reviews.position(session, message.path);
      if (from === -1) return;
      const file = files[(from + by + files.length) % files.length]!.summary();
      walk.reveal(file, file.line);
    };
    const fileNavigation =
      state.files.length > 1 && index !== -1
        ? {
            onPrevFile: (): void => step(-1),
            onNextFile: (): void => step(1),
            fileIndex: index + 1,
            fileCount: state.files.length,
          }
        : {};
    return {
      original: texts.original,
      acceptedBaseline: texts.acceptedBaseline,
      mode: "applied",
      onKeepHunk: (hunk) => hunkAction(session, message, "keepHunk", hunk),
      onKeepFile: () => keepFile(session, message.path),
      onRevertHunk: (hunk) => hunkAction(session, message, "revertHunk", hunk),
      onRevertFile: () => revertFile(session, message.path),
      onUnkeepHunk: (hunk) => unkeepHunk(session, message.path, hunk),
      onKeepAll: () => session.feature("review").publish("accept", {}),
      onFileFinished: walk.finished,
      onNextPendingFile: () => advanceToNextPendingFile(session, message.path, walk.reveal),
      onUndo: () => revertAllFor(session),
      fileLabel: message.name,
      ...fileNavigation,
    };
  };

  const renderTurnDiff = (session: ClientSession, message: ReviewFileDiff): void => {
    const reveal = (file: ReviewFile, line: number): void => openReviewFile(session, file, line);
    const finished = (): void => void advanceToNextPendingFile(session, message.path, reveal);
    if (isFullyAccepted(message)) {
      inlineDiff?.clear(session, message.path);
      const active = activePathFor(session);
      if (active !== null && samePath(active, message.path)) {
        finished();
      }
      return;
    }

    withReviewTexts(
      session,
      message,
      (texts) => {
        if (!isSelected(session)) return;
        inlineDiff?.set(
          session,
          message.path,
          appliedReviewOptions(session, message, texts, { reveal, finished }),
        );
      },
      (error) => {
        if (!session.signal.aborted)
          deps.onOpenError(`Couldn't load the review of ${message.name}: ${String(error)}`);
      },
    );
  };

  const renderReviewState = (session: ClientSession): void => {
    if (!isSelected(session)) {
      return;
    }
    ownPresentedReview(session);
    const state = reviews.board(session);
    const proposal = reviewProposals.get(session) ?? null;
    if (
      activeReview !== undefined &&
      (activeReview.session !== session || proposal === null || activeReview.id !== proposal.id)
    ) {
      clearPresentedProposal();
    }
    updateParkedReview(session);
    inlineDiff?.bindHistory(fileHistoryHandlers(session));
    inlineDiff?.setReviewHistory(state.history);
    const retained: string[] = [];
    for (const file of state.files) {
      const diff = file.diff();
      if (diff !== null) {
        retained.push(diff.path);
        renderTurnDiff(session, diff);
      }
    }
    if (proposal !== null) {
      presentProposal(session, proposal);
    }
    inlineDiff?.retainApplied(session, retained);
    commentProse?.refresh();
  };

  const applyReviewFor = (session: ClientSession, change: ReviewChange): void => {
    if (canCloseReview(reviews.board(session)) && !canCloseReview(change))
      void tabs.capture(session, REVIEW_TAB_KEY).close();
    const state = reviews.apply(session, change);
    reviewTexts.retain(
      session,
      state.files.flatMap((file) => file.diff() ?? []),
    );
    renderReviewState(session);
    if (!isSelected(session)) return;
    // A file that just became fully kept holds no diff to render; it still moves the reader on.
    for (const diff of change.diffs)
      if (isFullyAccepted(diff) && reviews.diffFor(session, diff.path) === null)
        renderTurnDiff(session, diff);
  };

  const resetReviewFor = (session: ClientSession): void => {
    if (isSelected(session)) {
      resetPresentedReview(session);
    }
    reviews.reset(session);
    reviewTexts.retain(session, []);
    reviewProposals.delete(session);
    renderReviewState(session);
  };

  const showProposal = (session: ClientSession, message: DiffProposal): void => {
    const priorActive = activePathFor(session);
    const addedTab = !openTabsFor(session).some((tab) => samePath(tab.path, message.path));
    reviewProposals.set(session, { ...message, priorActive, addedTab });
    activateDestinationFor(session, "navigation");
    openTabFor(session, message.path, {});
    renderReviewState(session);
  };

  const closeProposal = (session: ClientSession, id: string): void => {
    const proposal = reviewProposals.get(session) ?? null;
    if (proposal === null || proposal.id !== id) {
      return;
    }
    reviewProposals.delete(session);
    if (activeReview?.session === session && activeReview.id === id) {
      clearPresentedProposal();
    }
    if (proposal.addedTab) {
      dropReviewTabFor(session, proposal.path, proposal.priorActive);
    }
    if (isSelected(session)) {
      deps.onCurrentFileChanged(activePathFor(session));
      renderReviewState(session);
    }
  };

  const replaceProposals = (session: ClientSession, proposals: DiffProposal[]): void => {
    const next = proposals.at(-1);
    const current = reviewProposals.get(session) ?? null;
    if (next === undefined) {
      if (current !== null) {
        closeProposal(session, current.id);
      }
      return;
    }
    if (current?.id === next.id) {
      reviewProposals.set(session, { ...current, ...next });
      renderReviewState(session);
      return;
    }
    if (current !== null) {
      closeProposal(session, current.id);
    }
    showProposal(session, next);
  };

  const handleFileChanges = (
    session: ClientSession,
    changes: { path: string; kind: "updated" | "added" | "deleted" }[],
  ): void => {
    for (const change of changes) {
      if (change.kind !== "deleted") {
        continue;
      }
      const entry = openTabsFor(session).find((tab) => samePath(tab.path, change.path));
      if (entry !== undefined) {
        const wasActive = activePathFor(session) === entry.path;
        const result = closeTabFor(session, entry.path);
        if (result !== null && wasActive) {
          applyOrClear(session, result.next);
        }
      }
      host?.closeFile(session, entry?.path ?? change.path, true);
    }
    renderReviewState(session);
  };

  const offSessionFeatures = registerSessionFeature((session) => {
    const offContext = editorContexts.own(
      session,
      () => activeTabFor(session),
      deps.onEditorContextMenu,
    );
    const offReviewItems = reviewItems.own(session, () =>
      reviews.overviewFor(session).files.map((file) => file.summary().path),
    );
    editorSessions.add(session);
    let restoringEdits = Promise.resolve();
    const editor = session.feature("editor");
    const review = session.feature("review");
    const files = session.feature("files");
    const revise = session.feature("revise");
    const cleanups = [
      editor.handle<Record<string, never>, { session: EditorSession; basis: number } | null>(
        "flush",
        async () => {
          flushEditorSessionFor(session);
          await host?.flushSession(session);
          return editorSnapshotFor(session);
        },
      ),
      onHostEditorEdit<{
        path: string;
        line: number | null;
        fragment: string | null;
        preview?: boolean;
        rendered?: boolean;
        scratch?: boolean;
        intent: "navigation" | "background";
      }>(session, "openFile", (message) => {
        if (
          message.rendered === true &&
          (message.intent === "navigation" || !typingIn(session, message.path))
        ) {
          setViewMode(session, message.path, "preview");
        }
        openFileFor(
          session,
          message.path,
          message.fragment ?? message.line ?? undefined,
          message.preview === true,
          message.scratch === true,
          message.intent,
        );
      }),
      editor.on<{ id: string; path: string; title: string; markdown: string }>(
        "agentPlan",
        (message) => {
          setAgentPlan(session, message.path, message.id, message.title, message.markdown);
        },
      ),
      editor.on<{ path: string }>("agentPlanRemoved", (message) => {
        removeAgentPlan(session, message.path);
      }),
      onHostEditorEdit<{ path: string; kind: TabKind; intent: "navigation" | "background" }>(
        session,
        "openOverlay",
        ({ path, kind, intent }) => openOverlayTab(session, kind, path, intent),
      ),
      editor.on("reviewAsked", () => {
        reviewAskedFrom.set(session, activePathFor(session));
      }),
      onHostEditorEdit<{ viewState: ReviewPlacement | null }>(
        session,
        "openReview",
        ({ viewState }) => receiveReview(session, viewState),
      ),
      onHostEditorEdit<{ path: string; line: number }>(
        session,
        "openReviewFile",
        ({ path, line }) => receiveReviewFile(session, path, line),
      ),
      editor.on<DiffProposal>("showDiff", (message) => showProposal(session, message)),
      editor.on<{ proposals: DiffProposal[] }>("diffSnapshot", ({ proposals }) =>
        replaceProposals(session, proposals),
      ),
      editor.on<{ id: string }>("closeDiff", ({ id }) => closeProposal(session, id)),
      onHostEditorEdit<{ path: string }>(session, "closeTab", ({ path }) =>
        tabs.capture(session, path).close(),
      ),
      review.on<ReviewChange>("changes", (change) => applyReviewFor(session, change)),
      review.on<ReviewChaptersState>("chapters", (chapters) => {
        reviews.setChapters(session, chapters);
        // The file navigator walks the new order; the diffs themselves are unchanged, so nothing is re-rendered.
        if (isSelected(session)) updateParkedReview(session);
      }),
      review.on("reset", () => resetReviewFor(session)),
      revise.on<{ regions: ReviseRegion[] }>("state", ({ regions }) =>
        reviseMarks?.set(session, regions),
      ),
      // The host asks before it writes: only this page knows whether the buffer is dirty or the region moved.
      revise.handle<{ id: number }, { ok: boolean; reason: string }>("confirm", ({ id }) => {
        const refusal = reviseMarks?.verify(session, id) ?? null;
        return { ok: refusal === null, reason: refusal ?? "" };
      }),
      review.on<ReviewHistory>("history", (history) => {
        const state = reviews.setHistory(session, history);
        if (isSelected(session)) {
          inlineDiff?.bindHistory(fileHistoryHandlers(session));
          inlineDiff?.setReviewHistory(state.history);
        }
      }),
      files.on<{
        changes: { path: string; kind: "updated" | "added" | "deleted" }[];
      }>("changed", ({ changes }) => handleFileChanges(session, changes)),
      onEditorSessionChanged(session, () => scheduleReconciliation(session)),
      session.state.editor.subscribe((restored) => {
        if (restored?.session.review != null) {
          reviews.restore(session, restored.session.review);
        }
        if (restored !== null) {
          // A reconnect can replay the session while its previous sync is still saving the draft.
          restoringEdits = restoringEdits
            .then(async () => {
              const ready = await editorForDrafts;
              if (editorSessions.has(session)) await ready?.restoreEdits(session);
            })
            .catch((error: unknown) => session.connection.reportError(error));
        }
        if (restored !== null && editorMounted && isSelected(session)) {
          void rebindSession(session, "restore the editor session");
        }
      }),
    ];
    return () => {
      for (const cleanup of cleanups) {
        cleanup();
      }
      offContext();
      offReviewItems();
      navigation.detach(session);
      editorSessions.delete(session);
      pendingReconciliations.delete(session);
      if (!disposing) {
        if (sessionReplaced(session)) {
          host?.retireEdits(session);
        }
        host?.reconcileSession(session, []);
      }
    };
  });

  let presentedSession: ClientSession | null = null;
  const offSelection = onSelectedSession((session) => {
    const previous = presentedSession;
    presentedSession = session;
    if (previous !== null && previous !== session) {
      navigation.capture(previous);
      navigation.detach(previous);
    }
    if (!editorMounted) {
      reviews.select(session);
      return;
    }
    reviews.select(session);
    if (session === null) {
      clearPresentedProposal();
      resetPresentedReview(null);
      updateParkedReview(null);
      host?.clear();
      deps.onCurrentFileChanged(null);
      return;
    }
    ownPresentedReview(session);
    void rebindSession(session, "switch editor sessions");
  });

  interface ScratchSaveResult {
    scratchPath: string;
    savedPath: string;
  }

  const applyScratchSave = (session: ClientSession, result: ScratchSaveResult): void => {
    if (result.savedPath === "") {
      return;
    }
    const activation = convertScratchFor(session, result.scratchPath, result.savedPath);
    if (activation !== null) {
      presentTab(session, activation);
    }
    host?.closeFile(session, result.scratchPath, true);
  };

  // Ask the host to create a scratch buffer; it comes back as an open-file with `scratch: true`.
  const newFile = (session: ClientSession): void => {
    session.feature("editor").publish("newScratch", {});
  };

  const saveScratch = async (tab: TabOwner): Promise<void> => {
    const { session, entry } = tab;
    const native = !isBrowserHostedShell() && session.connection.isLocal;
    const name = native ? basename(entry.path) : await deps.promptScratchName(basename(entry.path));
    if (name === null) return;
    tab.assertLive();
    host?.cancelSave(session, entry.path);
    const payload = {
      path: entry.path,
      content: host?.contentOf(session, entry.path) ?? "",
      ...(native ? { suggestedName: name } : { name }),
    };
    const result = await session
      .feature("editor")
      .request<ScratchSaveResult, typeof payload>(
        native ? "saveScratchAs" : "saveScratchNamed",
        payload,
      );
    if (!tab.signal.aborted) applyScratchSave(session, result);
  };

  const save = (tab: TabOwner): boolean => {
    tab.assertLive();
    if (tab.entry.scratch)
      void saveScratch(tab).catch((error: unknown) => tab.session.connection.reportError(error));
    return true;
  };

  return {
    start,
    openFile: (session, path, line) => openFileFor(session, path, line, false, false, "navigation"),
    revealFile: (session: ClientSession, path: string, line: number | undefined) =>
      openFileFor(session, path, line, true, false, "reveal"),
    openAgentTab: openOverlayTab,
    focusEditor: focusEditorSurface,
    reviseSelection: ({ session, model }, selection) => {
      if (
        session === null ||
        model == null ||
        selection == null ||
        model.uri.scheme !== SESSION_FILE_SCHEME
      ) {
        return;
      }
      const startLine = selection.startLineNumber;
      // A selection ending at column 1 stops before that line, so the line isn't part of the region.
      const endLine =
        selection.endColumn === 1 && selection.endLineNumber > startLine
          ? selection.endLineNumber - 1
          : selection.endLineNumber;
      // Line content joined with \n: the host splices line ranges and compares its guard the same way, so a
      // CRLF file must not send the model's \r\n back.
      const originalText = model
        .getLinesContent()
        .slice(startLine - 1, endLine)
        .join("\n");
      const path = sessionUriHostPath(model.uri);
      void deps.promptRevision(endLine - startLine + 1).then((instruction) => {
        if (instruction === null) {
          return;
        }
        // Flush the pending save first, so the host's guard reads the same content the editor shows.
        afterFlush(session, path, "revising it", () =>
          session.feature("revise").publish("start", {
            path,
            startLine,
            endLineExclusive: endLine + 1,
            originalText,
            instruction,
          }),
        );
      });
    },
    openMatch: (session, path, line, column, focus) => {
      if (focus) {
        activateDestinationFor(session, "navigation");
      } else {
        navigation.depart(session);
      }
      presentTab(session, openTabFor(session, path, { line, column, focus, preview: true }));
    },
    newFile,
    save,
    flushDirty: () => host?.flushDirty() ?? Promise.resolve(),
    flushSession: (session) => host?.flushSession(session) ?? Promise.resolve(),
    afterFlush,
    openReview,
    userMovedOn,
    // The overview is the activation's own placement, so no restore of a saved place lands after it.
    showReviewOverview: (session) =>
      isSelected(session) && showUnifiedReview(session, { location: null, scrollTop: 0 }),
    hostReady: editorHostReady,
    filePresenter,
    previewDocument: (tab) => createPreviewDocument(() => editorContexts.forTab(tab)),
    captureTab: (tab) => {
      captureLocation(tab);
    },
    activeContent,
    reviewActive,
    parkedReviewCount: reviews.count,
    review: {
      scope: reviewScope,
      canClose: () => canCloseReview(reviews.overview()),
      overview: reviews.overview,
      overviewFor: reviews.overviewFor,
      configureDiff: (tab, inline, uri, message, walk, fail) => {
        const session = tab.session;
        reviews.overviewFor(session);
        withReviewTexts(
          session,
          message,
          (texts) => {
            const history = reviews.board(session).history;
            const options = appliedReviewOptions(session, message, texts, walk);
            inline.bindHistory(
              reviewHistoryHandlers(session, () => {
                const presentation = tab.presentation;
                return ({ path, line }) => {
                  if (
                    presentation?.signal.aborted ||
                    !isSelected(session) ||
                    activeTabFor(session) !== tab
                  )
                    return;
                  const file = reviewFileView(session, path);
                  if (file !== undefined) walk.reveal(file.summary(), line);
                };
              }),
            );
            inline.setReviewHistory(history);
            inline.setByUri(uri, options);
          },
          fail,
        );
      },
      toggleFileCollapsed: (session, path) => {
        const target = reviewFileView(session, path);
        if (target === undefined) {
          return false;
        }
        reviews.setFileCollapsed(session, target.summary().path, !target.collapsed());
        return true;
      },
      setSectionCollapsed: reviews.setSectionCollapsed,
      setFileCollapsed: (session, path, collapsed) => {
        reviews.setFileCollapsed(session, path, collapsed);
      },
      toggleFileContext: (session, path) => {
        const target = reviewFileView(session, path);
        if (target === undefined) {
          return false;
        }
        const full = isFullContext(target.context());
        reviews.setFileContext(session, target.summary().path, full ? [] : [FULL_CONTEXT]);
        if (!full) reviews.setFileCollapsed(session, target.summary().path, false);
        return true;
      },
      revealFileContext: (session, path, span) => {
        const target = reviewFileView(session, path);
        if (target !== undefined)
          reviews.setFileContext(session, path, [...target.context(), span]);
      },
      toggleFileTests: (session, path) => {
        const target = reviewFileView(session, path);
        const tests = target?.tests() ?? [];
        if (tests.length === 0) return false;
        const open = tests.some((test) => !test.open);
        reviews.setFileTests(
          session,
          target!.summary().path,
          tests.map((test) => ({ ...test, open })),
        );
        return true;
      },
      setFileTests: reviews.setFileTests,
      revert: tryRevertAll,
      keepFile: (session, path) => {
        const file = pendingReviewFile(session, path);
        if (file === null) {
          return false;
        }
        keepFile(session, file.path);
        return true;
      },
      setOrder: (session, order) => {
        if (order !== "files") reviews.showReadyChapters(session);
        session.feature("review").publish("setOrder", { order });
        return true;
      },
      keepChapter: (session, id) => {
        const paths =
          reviews
            .board(session)
            .chapters.find((group) => group.id === id)
            ?.files.filter((file) => file.pending())
            .map((file) => file.summary().path) ?? [];
        if (paths.length === 0) return false;
        keepFiles(session, paths);
        return true;
      },
      showChapter: reviews.showChapter,
      noteScroll: reviews.noteScroll,
      revertFile: (session, path) => {
        const file = pendingReviewFile(session, path);
        if (file === null) {
          return false;
        }
        revertFile(session, file.path);
        return true;
      },
      close: (session) => {
        if (!canCloseReview(reviews.board(session))) return false;
        session.feature("review").publish("close", {});
        return true;
      },
      keepAll: (session) => {
        if (reviews.board(session).files.length === 0) {
          return false;
        }
        session.feature("review").publish("accept", {});
        return true;
      },
      revertAll: (session) => {
        return tryRevertAll(session);
      },
      undoKeep: (session) => runReviewHistory(session, "onUndoKeep"),
      undoRevert: (session) => runReviewHistory(session, "onUndoRevert"),
      redo: (session) => runReviewHistory(session, "onRedo"),
      view: reviewView,
      switchView: switchReviewView,
    },
    tabs,
    nav: {
      capture: (session) => navigation.capture(session),
      back: (session) => {
        if (!isSelected(session)) return false;
        navigation.capture(session);
        const acted = session !== null && navHistoryFor(session).back();
        setNavRevision((revision) => revision + 1);
        return acted;
      },
      forward: (session) => {
        if (!isSelected(session)) return false;
        const acted = session !== null && navHistoryFor(session).forward();
        setNavRevision((revision) => revision + 1);
        return acted;
      },
      canBack: (session) => {
        navRevision();
        return navHistoryFor(session).canBack();
      },
      canForward: (session) => {
        navRevision();
        return navHistoryFor(session).canForward();
      },
    },
    symbols,
    dispose: () => {
      disposing = true;
      window.clearTimeout(initTimer);
      navigation.dispose();
      offEditorLocations();
      for (const sub of contentSubs) {
        sub.dispose();
      }
      previewReviewSub?.();
      commentProse?.dispose();
      reviseMarks?.dispose();
      inlineDiff?.dispose();
      host?.dispose();
      offSelection();
      offSessionFeatures();
    },
  };
}
