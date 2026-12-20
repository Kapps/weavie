import { Maximize2, Minimize2, X } from "lucide-solid";
import {
  createEffect,
  createMemo,
  createSignal,
  For,
  type JSX,
  lazy,
  on,
  onCleanup,
  onMount,
  Show,
  Suspense,
} from "solid-js";
import { AgentPane } from "./agent/AgentPane";
import { toggleAgentToolOutput } from "./agent/AgentToolOutput";
import { agentBackground, runningLocalBackground } from "./agent/agent-background-store";
import { cardFocusContext, namedCard, type OwnedCard, setCardCollapsed } from "./agent/agent-cards";
import { copyActiveAgentCodeBlock } from "./agent/agent-code-copy";
import { ownedTarget } from "./agent/agent-command-owner";
import { toggleActiveAgentMermaid } from "./agent/agent-mermaid";
import { agentScripts, scriptsArmed } from "./agent/agent-scripts-store";
import { registerTableCommands } from "./agent/agent-table-commands";
import { BackgroundStopPrompt } from "./agent/BackgroundStopPrompt";
import { confirmStopBackgroundWork } from "./agent/background-guard";
import { backgroundItemToOpen, backgroundTab } from "./agent/background-tab";
import { liveCard } from "./agent/card-tab";
import { openFindingPeek } from "./agent/finding-mentions";
import { showFindingRow } from "./agent/finding-navigation";
import { findingTarget } from "./agent/finding-target";
import {
  type AgentPaneModel,
  agentAuthenticationTerminalActive,
  agentPaneModel,
} from "./agent/pane-store";
import { registerScriptCommands } from "./agent/script-commands";
import { scriptPicker } from "./agent/script-picker";
import { viewAgentImage } from "./agent/view-agent-image";
import { WorkflowRunStatus } from "./agent/WorkflowRunStatus";
import { walkthroughFocusContext } from "./agent/walkthrough/walkthrough-page";
import {
  activeBackendId,
  activeBackendOffline,
  activeBackendPhase,
  backendName,
  backendPhase,
  beginClientSelection,
  type ClientSession,
  clientSession,
  connectedBackends,
  hostConnection,
  isBrowserHostedShell,
  isSelected,
  LOCAL_BACKEND_ID,
  type RolePick,
  registerViewFeature,
  requireOnScreen,
  selectedSession,
  type TermSession,
  waitForClientSession,
} from "./bridge";
import { AcpRegistryModal } from "./chrome/AcpRegistryModal";
import { ChoicePicker } from "./chrome/ChoicePicker";
import { ContextMenu, type ContextMenuEntry, type ContextMenuState } from "./chrome/ContextMenu";
import { CredentialPrompt } from "./chrome/CredentialPrompt";
import { confirm, confirmationRequest, settleConfirmation } from "./chrome/confirmation";
import { DeleteSessionDialog, type DeleteSessionState } from "./chrome/DeleteSessionDialog";
import { DiffAgainstPrompt } from "./chrome/DiffAgainstPrompt";
import { DeferredFocus } from "./chrome/deferred-focus";
import {
  desktopUpdateStatus,
  registerDesktopUpdateCommands,
  surfaceDesktopInstallOutcome,
} from "./chrome/desktop-update-store";
import { EditorFooter } from "./chrome/EditorFooter";
import {
  choicePickerOf,
  credentialPromptOf,
  dismissChoicePicker,
  dismissCredentialPrompt,
  pickChoice,
} from "./chrome/host-asks";
import { createInitialFileSearch } from "./chrome/initial-file-search";
import { installMiddleClickAutoscroll } from "./chrome/middle-click-autoscroll";
import { installNativeApplicationMenu } from "./chrome/native-application-menu";
import { OpenPrPrompt } from "./chrome/OpenPrPrompt";
import {
  focusOmnibar,
  focusOmnibarFileSearch,
  focusOmnibarPath,
} from "./chrome/omnibar-controller";
import { createOwnedSurface } from "./chrome/owned-surface";
import { PaneFooter } from "./chrome/PaneFooter";
import type { PopoverAnchor } from "./chrome/popover-position";
import { currentPullRequestStatus } from "./chrome/pull-request-store";
import { RecreateSessionPrompt } from "./chrome/RecreateSessionDialog";
import { RegisterAgentModal } from "./chrome/RegisterAgentModal";
import { RemoteAgentsPanel } from "./chrome/RemoteAgentsPanel";
import { ResizeFrame } from "./chrome/ResizeFrame";
import { lastLocation, panelPinned, setLastLocation } from "./chrome/rail-state";
import { addAgent, agentBackendId, agentFromArgs, removeAgent } from "./chrome/remote-agents";
import { SessionPanel } from "./chrome/SessionPanel";
import { SessionReloadBar } from "./chrome/SessionReloadBar";
import {
  seedSearch,
  setSearchOpener,
  stepSearchResult,
  toggleSearchOption,
} from "./chrome/search-store";
// Top-level import keeps the session store out of any hot-swapping component so the rail + selected-session
// status survive HMR.
import {
  beginSessionSelection,
  findSession,
  type RailSession,
  railSessions,
  remoteAgentRows,
  sessions,
  sessionsReceived,
  stepRailTarget,
} from "./chrome/session-store";
import { panelOrder } from "./chrome/session-summary";
import { TitleBar } from "./chrome/TitleBar";
import { UpdateOverlay } from "./chrome/UpdateOverlay";
import { UpdateRestartPrompt } from "./chrome/UpdateRestartPrompt";
import { UrlPrompt } from "./chrome/UrlPrompt";
import {
  backendBuildMismatch,
  surfacePostUpdateNotice,
  updateStateOf,
} from "./chrome/update-store";
import { hostWindowFocused, windowChrome, windowMaximized } from "./chrome/window-state";
import { registerWindowZoomCommands } from "./chrome/window-zoom";
import { installClipboardTrimming } from "./clipboard";
import { evaluateWhen, hasTextSelection, paneFocusContext, setContext } from "./commands/context";
import { installDoubleShift } from "./commands/double-shift";
import { keyHint } from "./commands/key-hint";
import { installKeybindings } from "./commands/keybindings";
import { liveIndexedKeyLabel, liveKeyHint } from "./commands/keys-live";
import {
  applySessionActivation,
  type CommandContext,
  captureCommandRunner,
  dispatchCommand,
  dispatchCommandFromCatalog,
  onSessionActivated,
  onTerminalActivated,
  registerCapturedCommand,
  registerCommand,
  runCommandWithFeedback,
} from "./commands/registry";
import { selectedText, trackDocumentSelection } from "./commands/selection";
import { invokeHostSessionCommand } from "./commands/session-recovery";
import { CommandIds, type CommandResult } from "./commands/types";
import { BlamePopover } from "./editor/BlamePopover";
import { blameTarget } from "./editor/blame-store";
import { ConfirmDialog } from "./editor/ConfirmDialog";
import { EditorEmptyState } from "./editor/EditorEmptyState";
import { createEditorCommands } from "./editor/editor-command-bindings";
import { createEditorController } from "./editor/editor-controller";
import { FixPrompt } from "./editor/FixPrompt";
import { runMediaAction } from "./editor/media/media-commands";
import { PlanReviewBar } from "./editor/plan/PlanReviewBar";
import { registerPrCommentCommands } from "./editor/pr-comments/pr-comment-commands";
import { EmbedLightbox } from "./editor/preview/EmbedLightbox";
import {
  closeEmbedZoom,
  stepEmbedZoom,
  zoomActiveEmbed,
  zoomedEmbed,
} from "./editor/preview/embed-zoom";
import { focusedBlockEditor, focusedPreviewReview } from "./editor/preview/preview-panes";
import { canPreview } from "./editor/preview/preview-registry";
import { RevisePrompt } from "./editor/RevisePrompt";
import { ReviewViewSwitch } from "./editor/review/ReviewViewSwitch";
import { reviewCommandBindings } from "./editor/review/review-commands";
import { registerReviewHintCommands } from "./editor/review-hints/review-hint-commands";
import { registerReviewItemCommands } from "./editor/review-items/review-item-commands";
import { SaveAsPrompt } from "./editor/SaveAsPrompt";
// Registers the per-session editor restore listener before the host's sync response; the
// store otherwise lives only in the later editor chunk, so the push would arrive with no listener. Also
// keeps it alive across HMR.
import {
  activePathFor,
  activeTabFor,
  flushEditorSessionFor,
  openTabsFor,
} from "./editor/session-store";
import { activeSourceEditor } from "./editor/source/source-edit";
import { onSourceEditError, openSourceTarget } from "./editor/source/source-store";
import TabContent from "./editor/TabContent";
import { TabStrip } from "./editor/TabStrip";
import { tabCommandBindings } from "./editor/tab-command-bindings";
import { cardTabPath, isFileTab, tabKind } from "./editor/tab-entry";

import { currentEditorOptions, onEditorOptionsChanged } from "./editor-options";
import { type FileAnchor, revealFileIn } from "./files/reveal";
import { fileIndexFor } from "./files/session-file-index";
import { directoryListingsFor } from "./files/session-files";
import { GettingStartedModal } from "./getting-started/GettingStarted";
import { createFullscreenColumn } from "./layout/fullscreen-column";
import { ThemePicker } from "./theme/ThemePicker";
import "./files/open-path";
import { closeFloatingPanel } from "./chrome/floating-panels";
import { paneOrder } from "./layout/geometry";
import { LayoutView } from "./layout/LayoutView";
import { createLayoutDocument, DEFAULT_LAYOUT_ROOT, resizeLayout } from "./layout/store";
import { ToolPanel } from "./layout/ToolPanel";
import { createToolPanels } from "./layout/tool-panels";
import { isTool, type LayoutNode } from "./layout/types";
import { requireSessionAddress } from "./messaging/message-envelope";
import type { MobileSurface } from "./mobile/MobileSurfaceBar";
import { MobileWorkspace } from "./mobile/MobileWorkspace";
import { createMobileBackSwipe } from "./mobile/mobile-back-swipe";
import { createMobileCommandPull } from "./mobile/mobile-command-pull";
import { createMobileHistory, type MobilePreview } from "./mobile/mobile-history";
import { createMobileVisualViewportStyle } from "./mobile/mobile-visual-viewport";
import { createSessionsOpening } from "./mobile/sessions-opening";
import type { SwipeSide } from "./mobile/sideways-drag";
import { useCompactMode } from "./mobile/useCompactMode";
import { reducedMotion } from "./motion";
// Session-attention intake (sounds + OS notifications): module-load side effect, like the session store.
import "./notifications/attention";
import "./notifications/intake";
import "./notifications/startup-tip";
import { installComposerClipboardCommand } from "./agent/composer-clipboard";
import { sessionRestoreKey, setNotifySink } from "./notify/notify";
import { Suggestions } from "./notify/Suggestions";
import { createToasts, Toasts } from "./notify/Toasts";
import { dismissSplash } from "./splash";
import { mark } from "./startup-timing";
import { installTerminalClipboardCommands } from "./terminal/host-clipboard";
import { ShellTabStrip } from "./terminal/ShellTabStrip";
import {
  activeShellTerminalId,
  selectShellTerminal,
  shellTerminalCatalogReceived,
  shellTerminals,
  stepShellTerminal,
} from "./terminal/shell-terminal-store";
import { TerminalView } from "./terminal/TerminalView";
import { openUrlExternal } from "./terminal/terminal-links";
import { applyChromeTheme } from "./theme";

const FileBrowser = lazy(() => import("./files/FileBrowser"));
const SearchPanel = lazy(() =>
  import("./chrome/SearchPanel").then((m) => ({ default: m.SearchPanel })),
);

// Host-injected shell config; absent in plain-browser dev, where there is no title bar and the floating Files
// button is the toggle.
const SHELL = window.__WEAVIE_SHELL__;
const NATIVE_SHELL = ["win", "mac", "linux"].includes(SHELL?.platform ?? "");
setContext("nativeShell", NATIVE_SHELL);

const AGENT_PANE_KIND = "terminal:claude";
// Maps a terminal-backed pane kind ("terminal:claude" / "terminal:shell") to its pane id.
const paneOf = (kind: string): TermSession => (kind === AGENT_PANE_KIND ? "claude" : "shell");

interface MobileTransition {
  direction: SwipeSide;
  gesture: "back" | "bar";
  move: MobilePreview;
  phase: "tracking" | "canceling" | "committing";
  progress: number;
  source: MobileSurface;
  target: MobileSurface;
}

function mobileTransitionStyle(transition: MobileTransition | null): string | undefined {
  if (transition === null) {
    return undefined;
  }
  const { direction, progress, source, target } = transition;
  if (source !== "inbox" && target !== "inbox") {
    const paneOffset = direction === 1 ? -50 * progress : -50 * (1 - progress);
    return `--mobile-pane-offset:${paneOffset}%`;
  }
  if (source === "inbox") {
    const paneOffset = direction * 100 * (1 - progress);
    const inboxOffset = -direction * 100 * progress;
    return `--mobile-pane-offset:${paneOffset}%;--mobile-inbox-offset:${inboxOffset}%`;
  }
  return `--mobile-pane-offset:${-direction * 100 * progress}%;--mobile-inbox-offset:0%`;
}

export default function App(): JSX.Element {
  const deferredFocus = new DeferredFocus(
    selectedSession,
    {
      request: (callback) => requestAnimationFrame(callback),
      cancel: (handle) => cancelAnimationFrame(handle),
    },
    window,
  );
  createEffect(() => {
    selectedSession();
    deferredFocus.invalidate();
  });
  onCleanup(() => deferredFocus.dispose());
  let editorContainer!: HTMLDivElement;
  const compactViewport = useCompactMode();
  // The compact browser shell removes the title bar that owns native window controls.
  const compact = (): boolean => {
    const caption = windowChrome()?.caption;
    return compactViewport() && (caption === undefined || caption === "none");
  };
  createInitialFileSearch(compact, selectedSession);
  const mobileVisualViewportStyle = createMobileVisualViewportStyle(compact);
  const mobileHistory = createMobileHistory(compact);
  const mobileSurface = mobileHistory.surface;
  const navigateMobileSurface = mobileHistory.select;
  const drillMobileSurface = mobileHistory.drill;
  const [mobileTransition, setMobileTransition] = createSignal<MobileTransition | null>(null);
  const localHost = () => hostConnection(LOCAL_BACKEND_ID)?.host;
  const publishMenuAction = (action: string, path?: string): boolean => {
    const host = localHost();
    if (host === undefined) {
      return false;
    }
    host.feature("window").publish("menu", path === undefined ? { action } : { action, path });
    return true;
  };
  // The selected host owns the tree; LayoutView owns only an in-flight resize preview.
  const layoutDocument = createLayoutDocument(() => selectedSession()?.connection.id ?? null);
  const layoutRoot = (): LayoutNode => layoutDocument()?.root ?? DEFAULT_LAYOUT_ROOT;
  // The pane that currently has keyboard focus (tracked from focusin), for the active highlight.
  const [focusedKind, setFocusedKind] = createSignal<string | null>(null);
  // Whether a tool panel holds keyboard focus; it is no pane, so the active pane stays behind it.
  const [toolFocused, setToolFocused] = createSignal(false);
  // Whether the active pane is fullscreened (fills the whole pane area; the session rail stays). Pure
  // layout-view state — the saved layout is never touched, so toggling off restores it exactly.
  const [fullscreen, setFullscreen] = createSignal(false);
  // The last pane the user actually worked in (claude/shell/editor). Unlike focusedKind it survives focus
  // moving to the omnibar / a dialog, so it's the stable fullscreen target and the pane Ctrl+N switches show.
  const [activePane, setActivePane] = createSignal<string | null>(null);
  const desktopFullscreen = (): boolean => fullscreen() && !compact();
  const fullscreenPane = (): string | null => (desktopFullscreen() ? activePane() : null);
  // Compact surfaces are history entries, so the browser navigates them too (its own edge gesture, the OS
  // back button). Following the surface keeps the active pane right however it changed.
  createEffect(() => {
    const surface = mobileSurface();
    if (compact() && surface !== "inbox") {
      setActivePane(surface);
    }
  });
  const previewMobileSurface = (
    target: MobileSurface,
    direction: SwipeSide,
    progress: number,
  ): void => {
    const transition = mobileTransition();
    if (transition?.phase === "tracking" && transition.target === target) {
      setMobileTransition({ ...transition, direction, progress });
      return;
    }
    if (transition?.phase === "committing") {
      transition.move.commit();
    } else {
      transition?.move.cancel();
    }
    const move = mobileHistory.preview(target);
    setMobileTransition(
      move === null
        ? null
        : {
            direction,
            gesture: "bar",
            move,
            phase: "tracking",
            progress,
            source: mobileSurface(),
            target,
          },
    );
  };
  const beginMobileBack = (): void => {
    const target = mobileHistory.backTarget();
    const move = target === null ? null : mobileHistory.preview(target);
    if (target === null || move === null) {
      return;
    }
    setMobileTransition({
      direction: -1,
      gesture: "back",
      move,
      phase: "tracking",
      progress: 0,
      source: mobileSurface(),
      target,
    });
  };
  // Only the gesture's start opens a back transition; every later tick moves that one. A gesture whose
  // transition was dropped mid-swipe therefore commits nothing instead of re-deriving a second move.
  const previewMobileBack = (progress: number): void => {
    const transition = mobileTransition();
    if (transition === null || transition.gesture !== "back" || transition.phase !== "tracking") {
      return;
    }
    setMobileTransition({ ...transition, progress });
  };
  const settleMobileTransition = (commit: boolean): void => {
    const transition = mobileTransition();
    if (transition === null) {
      return;
    }
    const progress = commit ? 1 : 0;
    if (!commit) {
      transition.move.cancel();
    }
    if (reducedMotion() || transition.progress === progress) {
      if (commit) {
        transition.move.commit();
      }
      setMobileTransition(null);
      return;
    }
    setMobileTransition({
      ...transition,
      phase: commit ? "committing" : "canceling",
      progress,
    });
  };
  const finishMobileTransition = (event: TransitionEvent): void => {
    const transition = mobileTransition();
    if (
      transition === null ||
      transition.phase === "tracking" ||
      event.propertyName !== "transform" ||
      !(event.target instanceof Element) ||
      !event.target.matches(
        transition.source === "inbox" || transition.target === "inbox"
          ? ".pane-area"
          : ".layout-root",
      )
    ) {
      return;
    }
    if (transition.phase === "committing") {
      transition.move.commit();
    }
    setMobileTransition(null);
  };
  // A navigation Weavie didn't drive leaves a transition without the surface it was moving off, so it can
  // neither preview nor commit — dropping it is what keeps one browser gesture from landing two moves.
  createEffect(() => {
    const transition = mobileTransition();
    if (
      transition !== null &&
      (transition.move.dropped() || transition.source !== mobileSurface())
    ) {
      setMobileTransition(null);
    }
  });
  const mobileCommandPull = createMobileCommandPull({
    canStart: () =>
      compact() && mobileTransition() === null && evaluateWhen("!omnibarOpen && !modalOpen"),
    onOpen: () => void runCommandWithFeedback(CommandIds.focusOmnibarCommands),
  });
  const mobileBackSwipe = createMobileBackSwipe({
    canStart: () => compact() && mobileTransition() === null && mobileHistory.backTarget() !== null,
    onCancel: () => settleMobileTransition(false),
    onCommit: () => settleMobileTransition(true),
    onProgress: previewMobileBack,
    onStart: beginMobileBack,
  });
  // Pane kinds in DFS order; index + 1 is the pane's Ctrl+N number. Always the REAL layout, so the numbers
  // stay stable in fullscreen.
  const paneNumbers = createMemo(() => paneOrder(layoutRoot()).filter((kind) => !isTool(kind)));
  const numberOf = (kind: string): number => paneNumbers().indexOf(kind) + 1;
  // Pane-switch badges show the effective focusPaneByIndex binding for their index, never a hardcoded key.
  const paneShortcut = (index: number): string =>
    liveIndexedKeyLabel(CommandIds.focusPaneByIndex, index);
  const mobileSurfaceTitle = (surface: MobileSurface, label: string): string => {
    if (surface === "inbox") {
      return `${label}${liveKeyHint(CommandIds.showSessions)}`;
    }
    const shortcut = paneShortcut(numberOf(surface));
    return shortcut === "" ? label : `${label} (${shortcut})`;
  };
  // What LayoutView renders: in fullscreen, just the active pane (filling the pane area); the others collapse
  // to display:none but stay mounted, preserving their terminal/editor state. Switching panes re-points this,
  // keeping each pane fullscreen. Off ⇒ the real layout, never mutated by fullscreen.
  const displayRoot = createMemo<LayoutNode>(() => {
    if (compact()) {
      const transition = mobileTransition();
      if (transition !== null && transition.source !== "inbox" && transition.target !== "inbox") {
        const panes =
          transition.direction === 1
            ? [transition.source, transition.target]
            : [transition.target, transition.source];
        return {
          type: "split",
          dir: "row",
          weights: [1, 1],
          children: panes.map((kind) => ({ type: "pane", id: `compact-${kind}`, kind })),
        };
      }
      if (transition !== null) {
        const kind = transition.source === "inbox" ? transition.target : transition.source;
        return { type: "pane", id: "compact-transition", kind };
      }
      const surface = mobileSurface();
      const kind = surface === "inbox" ? (activePane() ?? AGENT_PANE_KIND) : surface;
      return { type: "pane", id: "compact", kind };
    }
    const kind = fullscreenPane();
    return kind === null ? layoutRoot() : { type: "pane", id: "fullscreen", kind };
  });
  createEffect(() => {
    const enabled = compact();
    setContext("compact", enabled);
    if (enabled) {
      dismissSplash();
    }
  });
  const sessionKey = (session: ClientSession): string =>
    `${session.connection.id}\0${session.address.slot}\0${session.address.incarnation}`;
  const terminalPaneKey = (session: ClientSession, terminalId: string): string =>
    `${sessionKey(session)}\0${terminalId}`;
  // Each loaded session's terminal panes register their focus fn here on mount; focusPane resolves the active
  // backend and session's entry. (The editor focuses via the controller directly.)
  const terminalFocus = new Map<string, () => void>();
  // The child-set terminal title (OSC 0/2), shown in the shell pane header (the agent pane keeps its fixed label).
  const [paneTitles, setPaneTitles] = createSignal<Record<string, string>>({});
  const forgetTerminalPane = (key: string): void => {
    terminalFocus.delete(key);
    setPaneTitles((previous) => {
      if (!(key in previous)) {
        return previous;
      }
      const next = { ...previous };
      delete next[key];
      return next;
    });
  };
  // Whether the Ctrl+N pane-switch hint badges are shown (the editor.paneShortcutHints setting; live-updated).
  const [showPaneHints, setShowPaneHints] = createSignal(currentEditorOptions().paneShortcutHints);

  // Stable backend/session keys for the active backend's loaded sessions, so <For> never remounts a session's
  // terminals across rail pushes — keeping them alive makes a switch pure show/hide. Excludes dormant and
  // other-backend sessions while ensuring a backend switch remounts even when both backends use the same id.
  const terminalSessions = createMemo<ClientSession[]>(() =>
    sessions().flatMap((session) =>
      session.loaded && session.backendId === activeBackendId() && session.owner !== null
        ? [session.owner]
        : [],
    ),
  );
  const editorSessions = createMemo<ClientSession[]>(() =>
    sessions().flatMap((session) =>
      session.loaded && session.owner !== null ? [session.owner] : [],
    ),
  );
  const agentTerminalSessions = createMemo<ClientSession[]>(() =>
    sessions().flatMap((session) =>
      session.loaded &&
      session.backendId === activeBackendId() &&
      (session.agentSurface === "terminal" || agentAuthenticationTerminalActive(session.owner)) &&
      session.owner !== null
        ? [session.owner]
        : [],
    ),
  );
  // The exact session whose panes are shown (null before the first rail push).
  const activeTermSession = selectedSession;
  const selectedCatalogSession = createMemo<RailSession | null>(() => {
    const selected = selectedSession();
    return selected === null
      ? null
      : (sessions().find((session) => session.owner === selected) ?? null);
  });
  const currentPullRequest = createMemo(
    () => currentPullRequestStatus(activeTermSession())?.pullRequest ?? null,
  );
  createEffect(() => setContext("pullRequestAvailable", currentPullRequest() !== null));
  const activeAgentSurface = createMemo<"terminal" | "structured" | "unavailable" | null>(() => {
    return selectedCatalogSession()?.agentSurface ?? null;
  });
  createEffect(() => setContext("structuredAgent", activeAgentSurface() === "structured"));
  const authenticationTerminalActive = createMemo(() =>
    agentAuthenticationTerminalActive(selectedSession()),
  );
  const agentTerminalVisible = createMemo(
    () => activeAgentSurface() === "terminal" || authenticationTerminalActive(),
  );
  // Transcript state belongs to the exact session and is projected before selection can reveal it.
  const selectedAgentPane = createMemo<AgentPaneModel | null>(() =>
    activeAgentSurface() === "structured" && !authenticationTerminalActive()
      ? agentPaneModel(selectedSession())
      : null,
  );
  const activeProviderId = createMemo<string | null>(
    () => selectedCatalogSession()?.providerId ?? null,
  );
  const activeAgentInputProtocol = createMemo(
    () => selectedCatalogSession()?.agentInputProtocol ?? 1,
  );

  // Desktop opens the shared Sessions surface as a modal; compact mode keeps it as native navigation.
  const [sessionsModalOpen, setSessionsModalOpen] = createSignal(false);
  // The session Open Pull Request was invoked for: its repo is the one searched and opened in.
  const openPrPrompt = createOwnedSurface("Open Pull Request");
  const diffAgainstPrompt = createOwnedSurface("Diff Against");
  const [buildMismatchDismissed, setBuildMismatchDismissed] = createSignal(false);
  const visibleBuildMismatch = createMemo(() =>
    buildMismatchDismissed() || activeBackendOffline()
      ? null
      : backendBuildMismatch(activeBackendId()),
  );
  // The Add Remote Agent form, and whether cancelling it returns to the Sessions dialog it was opened from.
  const [registerAgent, setRegisterAgent] = createSignal<{ fromSessions: boolean } | null>(null);
  const [acpRegistryOpen, setAcpRegistryOpen] = createSignal(false);
  const [acpRegistryBackendId, setAcpRegistryBackendId] = createSignal(LOCAL_BACKEND_ID);
  // The cloud panel's anchor (computed from the cloud button's rect) when open, else null.
  const [remotePanelAnchor, setRemotePanelAnchor] = createSignal<PopoverAnchor | null>(null);
  // The popup anchors on the cloud button, which goes away with the last remote agent.
  createEffect(() => {
    if (remoteAgentRows().length === 0) setRemotePanelAnchor(null);
  });
  const toggleRemotePanel = (rect: DOMRect): void => {
    setRemotePanelAnchor((open) =>
      open !== null
        ? null
        : { left: rect.left, right: rect.right, top: rect.top, bottom: rect.bottom },
    );
  };
  const openSessions = (): void => {
    setRemotePanelAnchor(null);
    if (compact()) {
      navigateMobileSurface("inbox");
    } else {
      setSessionsModalOpen(true);
    }
  };
  const closeSessions = (): void => {
    setSessionsModalOpen(false);
  };
  const openAcpRegistry = (backendId: string): void => {
    closeSessions();
    setAcpRegistryBackendId(backendId);
    setAcpRegistryOpen(true);
  };
  const openRegisterAgent = (): void => {
    setRegisterAgent({ fromSessions: sessionsModalActive() });
    closeSessions();
    setRemotePanelAnchor(null);
  };
  const closeRegisterAgent = (): void => {
    const form = registerAgent();
    setRegisterAgent(null);
    if (form?.fromSessions) {
      openSessions();
    }
  };
  const sessionsModalActive = (): boolean => !compact() && sessionsModalOpen();
  createEffect(() => {
    if (compact()) {
      closeSessions();
    }
  });
  const dirListings = () => directoryListingsFor(selectedSession());
  const toolPanels = createToolPanels({
    backendId: activeBackendId,
    root: layoutRoot,
    compact,
    revealDock: () => setFullscreen(false),
    restoreFocus: () => focusPane(activePane() ?? "editor"),
  });
  const browserOpen = (): boolean => toolPanels.visible("files");
  const searchOpen = (): boolean => toolPanels.visible("search");
  // The "Open URL" prompt (web-tab address) belongs to the session it was invoked for: the URL opens there.
  const urlPrompt = createOwnedSurface("Open URL");
  // The file currently shown in the editor, tracked so the browser can highlight + reveal it.
  const [currentFile, setCurrentFile] = createSignal<string | null>(null);
  // User-facing toasts (e.g. an autosave write that failed) — surfaced rather than silently dropped.
  const { toasts, addToast, dismissToast, dismissKeyed, isLeaving, pauseToast, resumeToast } =
    createToasts();
  // Let subsystems without an App handle (e.g. the LSP client) raise toasts for failures the user must see.
  setNotifySink(addToast, dismissKeyed);
  // Now that toasts render, surface "updated to build N" if this page load followed an update reload.
  surfacePostUpdateNotice();
  const confirmDiscard = (names: string[]): Promise<boolean> =>
    confirm({
      title: names.length > 1 ? "Discard unsaved files?" : "Discard unsaved file?",
      body:
        names.length > 1
          ? `${names.length} unsaved scratch files will be discarded: ${names.join(", ")}.`
          : `"${names[0]}" has unsaved changes and isn't saved to a file yet. Discard it?`,
      confirmLabel: "Discard",
    });
  // A pending in-app "Save as" prompt for a scratch buffer (browser-served host, no native dialog): the
  // suggested name + the resolver the dialog settles with the chosen name (null on cancel).
  const [scratchNameReq, setScratchNameReq] = createSignal<{
    suggestedName: string;
    resolve: (name: string | null) => void;
  } | null>(null);
  const promptScratchName = (suggestedName: string): Promise<string | null> =>
    new Promise<string | null>((resolve) => setScratchNameReq({ suggestedName, resolve }));
  const settleScratchName = (name: string | null): void => {
    const req = scratchNameReq();
    if (req !== null) {
      setScratchNameReq(null);
      req.resolve(name);
    }
  };
  const [reviseReq, setReviseReq] = createSignal<{
    lineCount: number;
    resolve: (instruction: string | null) => void;
  } | null>(null);
  const promptRevision = (lineCount: number): Promise<string | null> =>
    new Promise<string | null>((resolve) => setReviseReq({ lineCount, resolve }));
  const settleRevision = (instruction: string | null): void => {
    const req = reviseReq();
    if (req !== null) {
      setReviseReq(null);
      req.resolve(instruction);
    }
  };
  // The right-click menu for the editor body + terminal panes (the tab strip / rail own their own).
  const [contextMenu, setContextMenu] = createSignal<ContextMenuState | null>(null);
  const selectedFileIndex = () => fileIndexFor(selectedSession());
  const indexRoot = (): string | null => selectedFileIndex().root;
  const openTabs = () => openTabsFor(selectedSession());
  const revealSelectedFile = (path: string, anchor: FileAnchor): void =>
    revealFileIn(selectedSession(), path, anchor, false);
  const [browserFilterRequest, setBrowserFilterRequest] = createSignal<{
    session: ClientSession;
  } | null>(null);

  // The Monaco editor + all diff/review orchestration; App feeds it host messages and commands.
  const editor = createEditorController({
    captureFocus: (session) => deferredFocus.capture(session),
    onEditorContextMenu: (connection, x, y) => editorCommands.openMenu(connection, x, y),
    onSaveError: (message) => addToast("error", message),
    onOpenError: (message) => addToast("warn", message),
    onCurrentFileChanged: setCurrentFile,
    onDestinationActivated: () => {
      setActivePane("editor");
      if (compact()) {
        drillMobileSurface("editor");
      }
    },
    fullscreenPane,
    showPane: (kind) => focusPane(kind),
    confirmDiscard,
    confirm,
    promptScratchName,
    promptRevision,
  });
  onMount(() => {
    const home = hostConnection(LOCAL_BACKEND_ID);
    if (desktopUpdateStatus() !== null && home !== undefined) {
      const hello = Promise.withResolvers<void>();
      onCleanup(home.onHello(() => hello.resolve()));
      surfaceDesktopInstallOutcome(Promise.all([hello.promise, editor.hostReady]));
    }
  });
  const editorCommands = createEditorCommands(editor, setContextMenu);
  // Entering or leaving fullscreen changes which location the session is at.
  const captureLocation = (): void => {
    const session = selectedSession();
    if (session !== null) editor.nav.capture(session);
  };
  createEffect(on(desktopFullscreen, captureLocation, { defer: true }));
  createEffect(() => {
    const session = selectedSession();
    setContext("navigationBackAvailable", session !== null && editor.nav.canBack(session));
    setContext("navigationForwardAvailable", session !== null && editor.nav.canForward(session));
    setContext("reviewAvailable", editor.parkedReviewCount() > 0);
    setContext("scriptsArmed", scriptsArmed(session));
    setContext("scriptsListed", agentScripts(session).length > 0);
  });
  // Find-in-files results open through the editor controller (preview tab, cursor on the match's column).
  setSearchOpener((session, match, focus) =>
    editor.openMatch(session, match.path, match.line, match.column, focus),
  );

  // Bring the editor up once, deferred one frame past the first terminal paint so the splash-removed shell
  // reveals before the multi-MB editor chunk's eval + Monaco creation jams the main thread. Idempotent: both
  // terminal panes fire onFirstRender, plus the liveness paths below.
  let editorStarted = false;
  const startEditorOnce = (): void => {
    if (editorStarted) {
      return;
    }
    editorStarted = true;
    requestAnimationFrame(() => editor.start(editorContainer));
  };

  // Liveness: terminal paint is the reveal trigger, but a structured agent plus an empty shell catalog has no
  // TerminalView to paint. Wait for that exact catalog before starting the editor so an empty persisted set can
  // reveal without racing the ordinary terminal-first path.
  createEffect(() => {
    const session = activeTermSession();
    if (
      sessionsReceived() &&
      (terminalSessions().length === 0 ||
        (session !== null &&
          shellTerminalCatalogReceived(session) &&
          !agentTerminalVisible() &&
          shellTerminals(session).length === 0))
    ) {
      startEditorOnce();
    }
  });

  // Fullscreen shows one pane at a time, so leaving one for another is a Back/Forward step.
  const switchPane = (kind: string): void => {
    const from = fullscreenPane();
    const step = from !== null && from !== kind;
    if (step) captureLocation();
    setActivePane(kind);
    if (step) captureLocation();
  };
  const focusPane = (kind: string): void => {
    deferredFocus.invalidate();
    // Mark it active first: in fullscreen this synchronously makes its slot the visible one (the others are
    // display:none), so the focus call below lands on an on-screen element rather than a hidden one.
    switchPane(kind);
    if (compact() && (kind === AGENT_PANE_KIND || kind === "terminal:shell" || kind === "editor")) {
      navigateMobileSurface(kind);
    }
    if (kind === "editor") {
      // An empty editor renders an opaque overlay over Monaco, so focusing it would park the caret out of sight.
      const session = selectedSession();
      if (session !== null && openTabsFor(session).length > 0) {
        editor.focusEditor(session);
      }
      return;
    }
    if (
      kind === AGENT_PANE_KIND &&
      activeAgentSurface() === "structured" &&
      !authenticationTerminalActive()
    ) {
      document.querySelector<HTMLTextAreaElement>(".agent-surface textarea")?.focus();
      return;
    }
    // Resolve the focusable xterm by the selected session id, so focus lands correctly regardless of
    // effect-flush timing on a switch.
    const session = activeTermSession();
    if (session !== null) {
      const terminalId = kind === AGENT_PANE_KIND ? "claude" : activeShellTerminalId(session);
      if (terminalId !== null) {
        terminalFocus.get(terminalPaneKey(session, terminalId))?.();
      } else if (kind === "terminal:shell") {
        document
          .querySelector<HTMLButtonElement>(
            '.terminal-surface[data-kind="terminal:shell"] .shell-tab-new',
          )
          ?.focus();
      }
    }
  };

  const editorPresence = {
    active: () => activePane() === "editor" && !toolFocused(),
    show: () => focusPane("editor"),
  };

  // Dismiss Sessions before focusing its destination: the modal makes the pane area inert.
  const presentSession = (session: ClientSession, created: boolean): void => {
    if (!isSelected(session)) {
      return;
    }
    const pane = created ? AGENT_PANE_KIND : compact() ? null : activePane();
    closeSessions();
    if (compact()) {
      navigateMobileSurface(AGENT_PANE_KIND);
    }
    if (pane !== null) {
      // The session arrives at this pane; it left no other, so this is no Back/Forward step.
      setActivePane(pane);
      focusPane(pane);
    }
  };

  onCleanup(onSessionActivated(({ session, created }) => presentSession(session, created)));
  onCleanup(
    onTerminalActivated(({ session, terminalId }) => {
      if (!selectShellTerminal(session, terminalId)) {
        return;
      }
      if (isSelected(session)) {
        focusPane("terminal:shell");
      }
    }),
  );

  const closeShellTerminal = async (session: ClientSession, id: string): Promise<void> => {
    let restoreFocus = deferredFocus.capture(session);
    const invoke = (force: boolean): Promise<CommandResult> =>
      session.feature("commands").request("invoke", {
        id: CommandIds.closeTerminal,
        args: { id, force },
      });
    const result = await invoke(false);
    if (!result.ok) {
      const busy = (result.data as { busy?: unknown } | undefined)?.busy === true;
      if (!busy) {
        throw new Error(result.error ?? "The terminal could not be closed.");
      }
      const approved = await confirm({
        title: "Close terminal?",
        body: "A command is still running in this terminal. Closing it will stop that command.",
        confirmLabel: "Close Terminal",
      });
      if (!approved) {
        return;
      }
      restoreFocus = deferredFocus.capture(session);
      const forced = await invoke(true);
      if (!forced.ok) {
        throw new Error(forced.error ?? "The terminal could not be closed.");
      }
    }
    restoreFocus(() => focusPane("terminal:shell"));
  };

  const stepTerminal = (session: ClientSession, delta: -1 | 1): boolean => {
    if (!stepShellTerminal(session, delta)) {
      return false;
    }
    focusPane("terminal:shell");
    return true;
  };

  // Flip the active file between Source and Preview, only when its type can preview. Returns whether it acted,
  // so the command DECLINES (key falls through to the editor) on a non-previewable file.
  const toggleActivePreview = (): boolean => {
    const session = selectedSession();
    const tab = session === null ? undefined : activeTabFor(session);
    const path = tab?.entry.path;
    if (
      session === null ||
      tab === undefined ||
      !isFileTab(tab.entry) ||
      path === undefined ||
      !canPreview(path)
    ) {
      return false;
    }
    void runCommandWithFeedback(CommandIds.toggleEditorPreview);
    return true;
  };

  const activeTabBinding = createMemo(() => {
    const session = selectedSession();
    return session === null ? undefined : activeTabFor(session);
  });
  const reviewView = () => {
    const session = selectedSession();
    return session === null ? undefined : editor.review.view(session);
  };
  createEffect(() => {
    const tab = activeTabBinding();
    setContext("unifiedReviewActive", tab !== undefined && tabKind(tab.entry) === "review");
  });

  const resultAddress = (result: { data?: unknown }): { slot: string; incarnation: string } => {
    const address = (result.data as { address?: unknown } | undefined)?.address;
    return requireSessionAddress(
      address,
      "The session operation did not return an exact live address.",
    );
  };

  // A "source" base branches from `source`, the session the composer was opened from.
  const createSessionAt = (
    backendId: string,
    source: ClientSession | null,
    args: {
      repo: string | null;
      branch?: string;
      base: "source" | "main";
      existing: boolean;
      folder?: boolean;
      prompt?: string;
      attachments?: { id: string; mime: string; dataB64: string }[];
      workflow?: string;
      roles?: Record<string, RolePick>;
      agentProviderId: string;
    },
  ): Promise<boolean> => {
    return dispatchCommandFromCatalog(backendId, CommandIds.newSession, {
      ...args,
      source: args.base === "source" && !args.existing ? source?.address : undefined,
    })
      .then((result) => {
        if (result.cancelled) return false;
        if (!result.ok) {
          throw new Error(result.error ?? "The session could not be created.");
        }
        return true;
      })
      .catch((error: unknown) => {
        addToast("error", error instanceof Error ? error.message : String(error));
        return false;
      });
  };

  // The same number can be open in two repos at once, so the spinner belongs to the session too.
  const openPrToastKey = (session: ClientSession, number: number): string =>
    `open-pr:${session.address.slot}:${number}`;

  const openPullRequestIn = (
    session: ClientSession,
    target: { number: number; owner: string; repo: string },
  ): void => {
    const toastKey = openPrToastKey(session, target.number);
    const backendId = session.connection.id;
    const commit = beginClientSelection();
    void session
      .feature("pullRequests")
      .request<
        {
          ok: boolean;
          error?: string;
          data?: unknown;
        },
        typeof target
      >("open", target)
      .then(async (result) => {
        if (!result.ok) {
          throw new Error(result.error ?? "The pull request could not be opened.");
        }
        const opened = await applySessionActivation(backendId, result, commit);
        if (opened !== null) editor.showReviewOverview(opened);
      })
      .then(() => dismissKeyed(toastKey))
      .catch((error: unknown) =>
        addToast("warn", error instanceof Error ? error.message : String(error), toastKey),
      );
  };

  // A new review's overview shows only if the user stayed on the same file and isn't choosing something in the
  // omnibar or a dialog: their own navigation while the diff computed is newer, so it wins.
  const diffAgainst = (session: ClientSession, reference: string): void =>
    openDiff(session, "diffAgainst", { reference });
  // A session holds one review; starting one replaces it with git's answer.
  const openDiff = (
    session: ClientSession,
    kind: "diffAgainst" | "diffAgainstBase",
    payload: object,
  ): void => {
    const activeAtRequest = activePathFor(session);
    type Answer = { outcome: "none" | "opened" | "resumed"; label: string };
    void session
      .feature("review")
      .request<Answer, object>(kind, payload)
      .then(({ outcome }) => {
        if (
          outcome === "none" ||
          activePathFor(session) !== activeAtRequest ||
          !evaluateWhen("!omnibarOpen && !modalOpen")
        )
          return;
        // A new review opens on the session overview.
        if (outcome === "opened") editor.showReviewOverview(session);
        else editor.openReview(session, undefined, undefined);
      })
      .catch((error: unknown) =>
        addToast("warn", error instanceof Error ? error.message : String(error)),
      );
  };

  const switchToSession = (session: RailSession): Promise<boolean> => {
    // A backend whose link is down can't serve the switch — refuse loudly at the click rather than paint
    // the optimistic highlight and queue a frame that would replay as a stale navigation on reconnect.
    if (backendPhase(session.backendId) !== "online") {
      addToast(
        "error",
        `Can't switch to ${session.label} — ${backendLabel(session.backendId)} isn't reachable right now (reconnecting…).`,
        `switch-offline:${session.backendId}`,
      );
      return Promise.resolve(false);
    }
    const toastKey = sessionRestoreKey(session.backendId, session.id);
    const commit = beginClientSelection();
    const endSelection = beginSessionSelection(session.backendId, session.id);
    const leaving = selectedSession();
    if (leaving !== null) flushEditorSessionFor(leaving);
    return editor
      .flushDirty()
      .then(async () => {
        let target = clientSession(session.backendId, session.id);
        if (target === undefined) {
          const loaded = await invokeHostSessionCommand(session.backendId, CommandIds.loadSession, {
            id: session.id,
          });
          if (loaded.cancelled) return null;
          if (!loaded.ok) {
            throw new Error(loaded.error ?? `Couldn't load ${session.label}.`);
          }
          target = await waitForClientSession(session.backendId, resultAddress(loaded));
        }
        commit(target);
        return target;
      })
      .then((activated) => {
        if (activated === null) return false;
        dismissKeyed(toastKey);
        presentSession(activated, false);
        return true;
      })
      .catch((error: unknown) => {
        addToast("error", error instanceof Error ? error.message : String(error), toastKey);
        return false;
      })
      .finally(endSelection);
  };

  // The tap that opens a session claims its Agent history entry; presenting the session fills it.
  const openFromInbox = (open: () => Promise<boolean>): Promise<boolean> => {
    const release = mobileHistory.reserve();
    return open().finally(release);
  };
  const openSession = (session: RailSession): Promise<boolean> => {
    if (!session.active) {
      return switchToSession(session);
    }
    const active = selectedSession();
    if (active !== null) {
      presentSession(active, false);
    }
    return Promise.resolve(active !== null);
  };

  // A backend's human name for connection messages ("the host" for the local headless link).
  const backendLabel = (id: string): string =>
    id === LOCAL_BACKEND_ID ? "the host" : backendName(id);
  // The active backend's human name for the reconnecting banner.
  const connectionLabel = (): string => backendLabel(activeBackendId());

  // The location to preselect in the New Session prompt: the last-used backend if still connected, else
  // local (a remembered agent that failed to reconnect falls back rather than picking a dead id).
  const defaultLocation = createMemo((): string => {
    const last = lastLocation();
    return connectedBackends().some((b) => b.id === last) ? last : "local";
  });
  const inboxActive = createMemo(() =>
    compact() ? mobileSurface() === "inbox" : sessionsModalOpen(),
  );
  const inboxOpening = createSessionsOpening(inboxActive, defaultLocation, selectedSession);

  // Switch to the next/prev LOADED chip in on-screen order (the pinned panel groups them) that stepRailTarget
  // picks (dormant and unreachable chips skipped); false falls the keystroke through when there's nothing to move to.
  const stepSessionCandidates = (): RailSession[] =>
    (panelPinned() ? panelOrder(railSessions()) : railSessions()).filter(
      (session) => session.loaded && !session.offline,
    );
  const stepSession = (delta: number): boolean => {
    const target = stepRailTarget(stepSessionCandidates(), delta);
    if (target === null) {
      return false;
    }
    switchToSession(target);
    return true;
  };
  createEffect(() =>
    setContext("sessionStepAvailable", stepRailTarget(stepSessionCandidates(), 1) !== null),
  );

  // A pending session delete, opened once weavie.session.delete (classify mode) returns the worktree state and
  // DeleteSessionDialog raises the matching confirm (clean / untracked / modified). `backendId` is the owning
  // host, so a remote session deleted from the cloud panel routes its classify + delete back to it.
  const [deleteReq, setDeleteReq] = createSignal<{
    id: string;
    label: string;
    state: DeleteSessionState;
    branchless: boolean;
    changedFiles: string[];
    changedCount: number;
    openPullRequest: number | null;
    backendId: string;
  } | null>(null);
  // Interactive delete (rail menu / cloud panel / palette): no args targets the selected session. Classify the
  // OWNING backend's worktree (weavie.session.delete with classify) to open the dialog at the right escalation.
  const promptDeleteSession = async (
    args: unknown,
    { session }: { session: ClientSession | null },
  ): Promise<void> => {
    const a = args as { id?: string; backendId?: string } | undefined;
    // A dormant row has no owner, so no session never names one.
    const active = session === null ? undefined : sessions().find((s) => s.owner === session);
    const id = a?.id ?? active?.id;
    const backendId = a?.backendId ?? active?.backendId ?? "local";
    if (id === undefined) {
      return;
    }
    const result = await dispatchCommand(CommandIds.deleteSession, {
      id,
      backendId,
      classify: true,
    });
    if (!result.ok) {
      addToast("warn", result.error ?? "Couldn't check the session for changes.");
      return;
    }
    const info = result.data as
      | {
          state?: DeleteSessionState;
          label?: string;
          branchless?: boolean;
          changedFiles: string[];
          changedCount: number;
          openPullRequest: number | null;
        }
      | undefined;
    const changedFiles = info?.changedFiles ?? [];
    setDeleteReq({
      id,
      label: info?.label ?? id,
      state: info?.state ?? "clean",
      branchless: info?.branchless === true,
      changedFiles,
      changedCount: info?.changedCount ?? changedFiles.length,
      openPullRequest: info?.openPullRequest ?? null,
      backendId,
    });
  };
  const promptReloadSession = async (args: unknown, context: CommandContext): Promise<void> => {
    const fields = args as { id?: string; backendId?: string } | undefined;
    const id = fields?.id ?? context.session?.address.slot;
    const backendId = fields?.backendId ?? context.session?.connection.id;
    const target = sessions().find((entry) => entry.id === id && entry.backendId === backendId);
    if (target === undefined) {
      addToast("warn", "That session is no longer here.");
      return;
    }
    const confirmed = await confirm({
      title: "Reload this session?",
      body: `Shells and any running agent turn in ${target.label} will stop. The conversation and your unsaved edits are kept.`,
      confirmLabel: "Reload",
    });
    if (!confirmed) {
      return;
    }
    const result = await dispatchCommand(CommandIds.reloadSession, { id, backendId });
    if (!result.ok && result.cancelled !== true) {
      addToast("error", result.error ?? "Couldn't reload the session.");
    }
  };

  const confirmDeleteSession = async (): Promise<void> => {
    const req = deleteReq();
    if (req === null) {
      return;
    }
    setDeleteReq(null);
    // A dirty worktree (untracked or modified) needs force, or git refuses the removal; so does a branchless
    // one, whose commits the removal discards. A confirmed kept folder is all the host may then delete for.
    const keepFolder = req.state === "kept";
    const result = await dispatchCommand(CommandIds.deleteSession, {
      id: req.id,
      backendId: req.backendId,
      force: !keepFolder && (req.state !== "clean" || req.branchless),
      keepFolder,
    });
    if (!result.ok && result.cancelled !== true) {
      addToast("warn", result.error ?? "Couldn't delete the session.");
    }
  };

  const onLayoutResize = async (expected: LayoutNode, root: LayoutNode): Promise<void> => {
    await resizeLayout(activeBackendId(), expected, root);
  };

  // Renders each stable pane slot. Agent terminals stay mounted; structured sessions share one selected tree.
  const openTerminalContextMenu = (event: MouseEvent, url: string | undefined): void => {
    const entries: ContextMenuEntry[] = [];
    if (url !== undefined) {
      entries.push(
        {
          commandId: CommandIds.openUrlExternal,
          args: { url },
          label: "Open in Browser",
        },
        { commandId: CommandIds.openUrl, args: { url }, label: "Open in Weavie" },
        { kind: "separator" },
      );
    }
    entries.push({ commandId: CommandIds.terminalCopy });
    if (!isBrowserHostedShell()) {
      entries.push({ commandId: CommandIds.terminalPaste });
    }
    entries.push(
      { commandId: CommandIds.terminalClear },
      { kind: "separator" },
      { commandId: CommandIds.focusOmnibarCommands, label: "Command Palette" },
    );
    setContextMenu({
      runCommand: captureCommandRunner(),
      x: event.clientX,
      y: event.clientY,
      ...(url !== undefined ? { header: url } : {}),
      entries,
    });
  };

  const renderPane = (kind: string): JSX.Element => {
    if (isTool(kind)) {
      const [mounted, setMounted] = createSignal(false);
      createEffect(() => {
        if (toolPanels.visible(kind)) setMounted(true);
      });
      return (
        <Show when={mounted()}>
          <ToolPanel
            kind={kind}
            title={kind === "files" ? "File Browser" : "Find in Files"}
            panels={toolPanels}
          >
            <Suspense>
              <Show when={kind === "files"} fallback={<SearchPanel visible={searchOpen()} />}>
                <Show when={indexRoot() !== null}>
                  <FileBrowser
                    root={indexRoot()!}
                    session={selectedSession()}
                    index={selectedFileIndex()}
                    filterRequest={browserFilterRequest()}
                    onFilterRequestHandled={() => setBrowserFilterRequest(null)}
                    listings={dirListings()}
                    currentFile={currentFile()}
                    onOpen={(path) => revealSelectedFile(path, undefined)}
                  />
                </Show>
              </Show>
            </Suspense>
          </ToolPanel>
        </Show>
      );
    }
    if (kind === "editor") {
      return (
        <div
          class="editor-surface"
          classList={{ active: focusedKind() === "editor" }}
          data-kind="editor"
          data-surface="editor"
        >
          <TabStrip
            session={selectedSession}
            tabs={openTabs}
            activePath={() => activePathFor(selectedSession())}
            controller={editor}
            trailing={
              <>
                <Show when={editor.parkedReviewCount() > 0}>
                  <ReviewViewSwitch view={reviewView()} />
                </Show>
                <Show when={editor.review.canClose()}>
                  <button
                    type="button"
                    class="editor-review-action editor-review-close ui-button"
                    title={`Close Diff${keyHint(CommandIds.reviewClose)}`}
                    onClick={() => void runCommandWithFeedback(CommandIds.reviewClose)}
                  >
                    <span class="ui-icon">
                      <X />
                    </span>
                    Close Diff
                  </button>
                </Show>
                {paneHeadEnd("editor")}
              </>
            }
          />
          <div class="editor-pane">
            <div class="editor" role="application" data-editor-theme ref={editorContainer} />
            {/* No file open: cover the blank Monaco host with an identity + keyboard-first starter actions. */}
            <Show when={openTabs().length === 0}>
              <EditorEmptyState reviewCount={editor.parkedReviewCount()} />
            </Show>
            <TabContent
              session={selectedSession()}
              sessions={editorSessions}
              controller={editor}
              pane={editorPresence}
            />
          </div>
          <PlanReviewBar session={selectedSession()} afterFlush={editor.afterFlush} />
          <EditorFooter
            session={selectedSession()}
            onOpenRecent={(path) => {
              const session = selectedSession();
              if (session !== null) editor.openFile(session, path, undefined);
            }}
            root={() => indexRoot() ?? ""}
          />
        </div>
      );
    }
    if (kind === AGENT_PANE_KIND) {
      const pane = paneOf(kind);
      return (
        <div class="agent-slot-stack">
          <Show when={selectedAgentPane()} keyed>
            {(model) => (
              <AgentPane
                backendId={selectedCatalogSession()?.backendId ?? LOCAL_BACKEND_ID}
                compact={compact()}
                inputProtocol={activeAgentInputProtocol()}
                model={model}
                providerId={activeProviderId()}
                active={focusedKind() === AGENT_PANE_KIND}
                headEnd={paneHeadEnd(kind)}
                onFocus={() => {
                  if (!compact() || mobileSurface() === kind) {
                    focusPane(kind);
                  }
                }}
              />
            )}
          </Show>
          <div
            class="terminal-surface agent-terminal-surface"
            classList={{
              active: agentTerminalVisible() && focusedKind() === AGENT_PANE_KIND,
              hidden: !agentTerminalVisible(),
            }}
            data-kind={kind}
            data-surface="terminal"
          >
            <div
              class="pane-head"
              role="toolbar"
              onMouseDown={(event) => {
                event.preventDefault();
                focusPane(kind);
              }}
            >
              <span class="pane-label">
                {authenticationTerminalActive() ? "Agent sign in" : "Claude Code"}
              </span>
              <WorkflowRunStatus session={selectedSession()} interactive={false} />
              {paneHeadEnd(kind)}
            </div>
            <div class="pane-body">
              <For each={agentTerminalSessions()}>
                {(session) => {
                  const paneKey = terminalPaneKey(session, "claude");
                  const selected = (): boolean => isSelected(session);
                  onCleanup(() => forgetTerminalPane(paneKey));
                  return (
                    <div class="term-host" classList={{ hidden: !selected() }}>
                      <TerminalView
                        session={session}
                        pane={pane}
                        terminalId="claude"
                        active={selected() && agentTerminalVisible()}
                        onFirstRender={() => {
                          dismissSplash();
                          startEditorOnce();
                        }}
                        onFocusReady={(focus) => terminalFocus.set(paneKey, focus)}
                        onTitle={(title) =>
                          setPaneTitles((prev) => ({ ...prev, [paneKey]: title }))
                        }
                        onContextMenu={openTerminalContextMenu}
                      />
                    </div>
                  );
                }}
              </For>
            </div>
          </div>
        </div>
      );
    }
    const shellTitle = (session: ClientSession, id: string, index: number): string => {
      const title = paneTitles()[terminalPaneKey(session, id)];
      return title !== undefined && title.length > 0 ? title : `Terminal ${index + 1}`;
    };
    const selectTerminal = (session: ClientSession, id: string): void => {
      if (selectShellTerminal(session, id)) {
        focusPane("terminal:shell");
      }
    };
    return (
      <div
        class="terminal-surface"
        classList={{ active: focusedKind() === kind }}
        data-kind={kind}
        data-surface="terminal"
      >
        <ShellTabStrip
          terminals={() => shellTerminals(activeTermSession())}
          activeId={() => activeShellTerminalId(activeTermSession())}
          title={(id, index) => {
            const session = activeTermSession();
            return session === null ? `Terminal ${index + 1}` : shellTitle(session, id, index);
          }}
          trailing={paneHeadEnd(kind)}
          onSelect={(id) => {
            const session = activeTermSession();
            if (session !== null) {
              selectTerminal(session, id);
            }
          }}
          onClose={(id) => void runCommandWithFeedback(CommandIds.closeTerminalPrompt, { id })}
          onNew={() => void runCommandWithFeedback(CommandIds.newTerminal)}
        />
        <div class="pane-body">
          {/* Every loaded tab retains its xterm and scrollback; only the selected session/tab is shown. */}
          <For each={terminalSessions()}>
            {(session) => {
              return (
                <For each={shellTerminals(session)}>
                  {(id) => {
                    const paneKey = terminalPaneKey(session, id);
                    const isActive = (): boolean =>
                      isSelected(session) && activeShellTerminalId(session) === id;
                    onCleanup(() => forgetTerminalPane(paneKey));
                    return (
                      <div class="term-host" classList={{ hidden: !isActive() }}>
                        <TerminalView
                          session={session}
                          pane="shell"
                          terminalId={id}
                          active={isActive()}
                          onFirstRender={() => {
                            dismissSplash();
                            startEditorOnce();
                          }}
                          onFocusReady={(focus) => terminalFocus.set(paneKey, focus)}
                          onTitle={(title) =>
                            setPaneTitles((prev) => ({ ...prev, [paneKey]: title }))
                          }
                          onContextMenu={openTerminalContextMenu}
                        />
                      </div>
                    );
                  }}
                </For>
              );
            }}
          </For>
        </div>
        {/* One status footer for both terminal panes, on the bottom (shell) pane; it carries the Claude
            session status too, so the Claude pane stays chrome-free below its TUI. */}
        {kind === "terminal:shell" && <PaneFooter session={selectedSession()} />}
      </div>
    );
  };

  const toggleBrowser = (): void => {
    void (
      browserOpen() && !fullscreen() ? toolPanels.close("files") : toolPanels.open("files")
    ).catch((error: unknown) => addToast("warn", String(error)));
  };

  // Fullscreen the active pane (Toggle Fullscreen Pane command). Entering with nothing focused yet lands on
  // the first pane so there's always something to fill the view; the session rail stays (it's outside LayoutView).
  const toggleFullscreen = (): void => {
    if (!fullscreen() && activePane() === null) {
      const first = paneNumbers()[0];
      if (first !== undefined) {
        focusPane(first);
      }
    }
    setFullscreen((on) => !on);
  };
  const fullscreenKeyHint = (): string => keyHint(CommandIds.toggleFullscreenPane);
  const fullscreenColumn = createFullscreenColumn();
  // The end of a pane's head: its fullscreen toggle (targeting this pane) and its Ctrl+N badge.
  const paneHeadEnd = (kind: string): JSX.Element => (
    <>
      <Show when={!compact()}>
        <button
          type="button"
          class="pane-fullscreen ui-icon-button"
          title={`${fullscreen() ? "Exit fullscreen" : "Fullscreen"}${fullscreenKeyHint()}`}
          aria-pressed={fullscreen()}
          onMouseDown={(event) => event.preventDefault()}
          onClick={() => {
            if (!fullscreen()) focusPane(kind);
            toggleFullscreen();
          }}
        >
          {fullscreen() ? <Minimize2 /> : <Maximize2 />}
        </button>
      </Show>
      <Show when={showPaneHints() && paneShortcut(numberOf(kind)) !== ""}>
        <span class="pane-shortcut ui-kbd">{paneShortcut(numberOf(kind))}</span>
      </Show>
    </>
  );

  onMount(() => {
    // Apply the active theme to Weavie's chrome. The controller owns the active theme + override ops and
    // also drives Monaco + xterm; this pushes the chrome's CSS vars.
    applyChromeTheme();
    mark("shell-mounted");

    // Registered remote agents are connected by remote-agents.ts when the host pushes the persisted registry on
    // `ready` (best-effort; a down runner just logs and is skipped) — no startup call needed here.

    // Occluded-launch backstop for the editor bring-up (see startEditorOnce + the liveness effect above): a
    // window hidden at launch pauses rAF, so a loaded terminal never paints its first frame and the fast path
    // never fires. Start the editor when the tab first becomes visible — no fixed timer that could fire
    // mid-reveal on a healthy launch. (A launch with zero loaded terminals is handled by the effect, which
    // isn't rAF-gated.)
    if (document.visibilityState !== "visible") {
      document.addEventListener("visibilitychange", () => startEditorOnce(), { once: true });
    }

    const offViewBinding = registerViewFeature((session) => {
      const cleanups = [
        session
          .feature("view")
          .on<{ kind: string; terminalId?: string }>("focusPane", ({ kind, terminalId }) => {
            if (kind === "terminal:shell" && terminalId !== undefined) {
              selectShellTerminal(session, terminalId);
            }
            const active = document.activeElement;
            const typingInOverlay =
              active instanceof HTMLElement &&
              !active.classList.contains("xterm-helper-textarea") &&
              (active.tagName === "INPUT" || active.tagName === "TEXTAREA");
            if (!typingInOverlay) {
              focusPane(kind);
            }
          }),
        session
          .feature("view")
          .on<{ query: string; line: number | null; fragment: string | null }>(
            "focusOmnibar",
            ({ query, line, fragment }) =>
              focusOmnibarFileSearch(query, fragment ?? line ?? undefined),
          ),
      ];
      return () => {
        for (const cleanup of cleanups) {
          cleanup();
        }
      };
    });
    const offSourceErrors = onSourceEditError((error) => {
      const shown =
        isSelected(error.session) &&
        (activeSourceEditor()?.showSaveError(error.target, error.message, error.stale) ?? false);
      if (!shown) {
        addToast("error", `Notion edit failed: ${error.message}`);
      }
    });

    // Commands: register the web-side handlers, then install the capture-phase keybinding resolver. Core
    // commands route to the host. See docs/specs/commands.md.
    const offCommands = [
      ...registerTableCommands(),
      // Returns false when there's no pane at that number, so an unbound Ctrl+digit falls through to the
      // focused xterm/Monaco.
      registerCommand(CommandIds.focusPaneByIndex, (args) => {
        const index = Number((args as { index?: unknown } | undefined)?.index);
        if (!Number.isFinite(index)) {
          return false;
        }
        const kind = paneNumbers()[index - 1];
        if (kind === undefined) {
          return false;
        }
        // Re-pressing the editor's focus number while it's already focused toggles Source/Preview (on a
        // non-previewable file toggleActivePreview declines, so this just re-focuses the editor).
        if (kind === "editor" && focusedKind() === "editor" && toggleActivePreview()) {
          return true;
        }
        focusPane(kind);
        return true;
      }),
      registerCommand(CommandIds.toggleFullscreenPane, () => toggleFullscreen()),
      registerCommand(CommandIds.toggleAgentAside, (args, context) => {
        const named = namedCard(args);
        if (named === null) {
          const toggle = ownedTarget<OwnedCard>(cardFocusContext)?.toggle;
          if (toggle == null) return false;
          toggle();
          return true;
        }
        const collapsed = (args as { collapsed?: unknown }).collapsed;
        if (named.kind !== "aside" && named.kind !== "dashboard" && named.kind !== "walkthrough")
          throw new Error("Only a BTW, dashboard or walkthrough card collapses.");
        if (typeof collapsed !== "boolean")
          throw new Error("Say whether to collapse the card: collapsed true or false.");
        setCardCollapsed(liveCard(context.session, named), named, collapsed);
        return true;
      }),
      ...(
        [
          [CommandIds.nextWalkthroughStop, 1],
          [CommandIds.previousWalkthroughStop, -1],
        ] as const
      ).map(([id, delta]) =>
        registerCommand(id, () => {
          const step = ownedTarget<(delta: number) => void>(walkthroughFocusContext);
          step?.(delta);
          return step !== undefined;
        }),
      ),
      ...([CommandIds.stopAgentAside, CommandIds.retryWalkthrough] as const).map((id) =>
        registerCommand(id, async (args, context) => {
          const named = (args as { conversationId?: unknown } | undefined)?.conversationId;
          const owned = named === undefined ? ownedTarget<OwnedCard>(cardFocusContext) : undefined;
          const conversationId =
            typeof named === "string"
              ? named
              : owned?.card.kind === "aside"
                ? owned.card.conversationId
                : undefined;
          if (conversationId === undefined) return false;
          const session = liveCard(owned?.session ?? context.session, {
            kind: "aside",
            conversationId,
          });
          const agent = session.feature("agent");
          if (id === CommandIds.retryWalkthrough)
            await agent.request("retryWalkthrough", { conversationId });
          else agent.publish("stopAside", { conversationId });
          return true;
        }),
      ),
      registerCommand(CommandIds.openAgentCard, (args, context) => {
        const named = namedCard(args);
        const owned = named === null ? ownedTarget<OwnedCard>(cardFocusContext) : undefined;
        const card = named ?? owned?.card;
        if (card === undefined) return false;
        const session = liveCard(owned?.session ?? context.session, card);
        const background = (args as { background?: unknown } | undefined)?.background === true;
        editor.openAgentTab(
          session,
          card.kind,
          cardTabPath(card),
          background ? "background" : "navigation",
        );
        return true;
      }),
      registerCapturedCommand(
        CommandIds.commentAgentFinding,
        ({ session }) => findingTarget(session)?.comment ?? (() => false),
      ),
      ...(
        [
          [CommandIds.previousAgentFinding, -1],
          [CommandIds.nextAgentFinding, 1],
        ] as const
      ).map(([id, direction]) =>
        registerCommand(id, (_args, { session }) =>
          session === null
            ? false
            : (findingTarget(session)?.step(direction) ??
              agentPaneModel(session)?.findingNavigation.step(direction) ??
              false),
        ),
      ),
      registerCommand(
        CommandIds.playAgentFinding,
        (_args, { session }) => findingTarget(session)?.play() ?? false,
      ),
      registerCommand(
        CommandIds.focusAgentFinding,
        (_args, { session }) =>
          (session !== null && agentPaneModel(session)?.findingNavigation.focus()) || false,
      ),
      registerCapturedCommand(CommandIds.peekAgentFinding, ({ session }) => {
        const anchor = document.activeElement;
        return () => !!session && anchor instanceof HTMLElement && openFindingPeek(session, anchor);
      }),
      registerCommand(CommandIds.openFindingActivity, (args, { session }) => {
        if (!session) return false;
        const model = agentPaneModel(session);
        if (!model) return false;
        const readers = model.readers;
        const id = (args as { id?: string } | undefined)?.id;
        const key = id
          ? readers.latest().get(model.findings().get(id)?.block?.key ?? "")?.key
          : readers.selection()
            ? undefined
            : readers.events().at(-1)?.key;
        if (id && !key) return false;
        readers.closePeek();
        editor.openAgentTab(session, "findings", "weavie:finding-activity", "navigation");
        if (key) readers.select(key);
        return true;
      }),
      registerCommand(CommandIds.showAgentFinding, (args, context) => {
        const model = context.session === null ? null : agentPaneModel(context.session);
        const { id, conversationId } = (args ?? {}) as { id?: string; conversationId?: string };
        if (!context.session || !model || !id) return false;
        if (conversationId) {
          const card = model
            .conversation(conversationId)
            ?.asideEntries?.find((entry) => entry.findingRows?.some((row) => row.block?.id === id));
          if (!card) return false;
          showFindingRow(
            context.session,
            card,
            card.findingRows!.findIndex((row) => row.block?.id === id),
          );
          editor.openAgentTab(
            context.session,
            "aside",
            cardTabPath({ kind: "aside", conversationId }),
            "navigation",
          );
          model.readers.setContextRow({ conversationId, card: card.id });
          return true;
        }
        const entry = model.findings().get(id);
        if (entry === undefined) return false;
        // The pane first, so the row is revealed where it can be measured.
        if ((fullscreenPane() ?? AGENT_PANE_KIND) !== AGENT_PANE_KIND || compact()) {
          focusPane(AGENT_PANE_KIND);
        }
        model.findingNavigation.show(entry.id);
        return true;
      }),
      registerCommand(CommandIds.revealWorkflowStage, (args, context) => {
        const model = context.session === null ? null : agentPaneModel(context.session);
        if (model == null) throw new Error("Select a session to show its workflow stage.");
        if ((fullscreenPane() ?? AGENT_PANE_KIND) !== AGENT_PANE_KIND || compact()) {
          focusPane(AGENT_PANE_KIND);
        }
        return model.revealStage(String((args as { visit?: unknown } | undefined)?.visit));
      }),
      registerCommand(CommandIds.openBackgroundItem, (args, context) => {
        if (context.session === null)
          throw new Error("Select a session to open its background work.");
        const id = (args as { id?: unknown } | undefined)?.id;
        const { kind, path } = backgroundTab(
          backgroundItemToOpen(agentBackground(context.session), id),
        );
        editor.openAgentTab(context.session, kind, path, "navigation");
      }),
      registerScriptCommands(
        (session, path) => editor.openAgentTab(session, "script", path, "navigation"),
        (session, path) => editor.openFile(session, path, undefined),
      ),
      registerCommand(CommandIds.toggleAgentToolOutput, toggleAgentToolOutput),
      registerCommand(CommandIds.viewAgentImage, (_args, { session }) => viewAgentImage(session)),
      registerCommand(CommandIds.toggleAgentMermaidPreview, () => toggleActiveAgentMermaid()),
      registerCommand(CommandIds.copyAgentCodeBlock, () => copyActiveAgentCodeBlock()),
      registerCommand(CommandIds.toggleFileBrowser, () => toggleBrowser()),
      registerCommand(CommandIds.filterFileBrowser, async (_args, { session }) => {
        if (session === null) throw new Error("Select a session to filter files.");
        requireOnScreen(session);
        // Revealed without focus: the filter request focuses its own session's input.
        await toolPanels.reveal("files");
        requireOnScreen(session);
        setBrowserFilterRequest({ session });
      }),
      registerCommand(CommandIds.dockFileBrowser, () => toolPanels.toggleDock("files")),
      registerCommand(CommandIds.dockSearch, () => toolPanels.toggleDock("search")),
      registerCommand(CommandIds.closeFloatingPanel, closeFloatingPanel),
      registerCommand(CommandIds.closeToolPanel, () => {
        const kind = document.activeElement?.closest("[data-tool]")?.getAttribute("data-tool");
        return kind != null && isTool(kind) ? toolPanels.close(kind) : false;
      }),
      // Terminal copy/paste (act on the focused xterm, clipboard via the host); gated terminalFocused.
      installTerminalClipboardCommands(),
      installComposerClipboardCommand(),
      registerCommand(CommandIds.closeTerminalPrompt, (args, context) => {
        const requested = (args as { id?: unknown } | undefined)?.id;
        const id =
          typeof requested === "string" ? requested : activeShellTerminalId(context.session);
        if (context.session === null) {
          return false;
        }
        if (id === null || id.length === 0) {
          addToast("warn", "No shell terminal is open.");
          return true;
        }
        return closeShellTerminal(context.session, id);
      }),
      registerCommand(CommandIds.nextTerminalTab, (_args, context) =>
        context.session === null ? false : stepTerminal(context.session, 1),
      ),
      registerCommand(CommandIds.prevTerminalTab, (_args, context) =>
        context.session === null ? false : stepTerminal(context.session, -1),
      ),
      registerCommand(CommandIds.focusOmnibarFiles, () => focusOmnibar("file")),
      registerCommand(CommandIds.focusOmnibarCommands, () => focusOmnibar("command")),
      registerCommand(CommandIds.openFileByPath, () => focusOmnibarPath(indexRoot() ?? "")),
      registerCommand(CommandIds.goToSymbol, () => focusOmnibar("docSymbol")),
      registerCommand(CommandIds.goToWorkspaceSymbol, () => focusOmnibar("wsSymbol")),
      // Find in Files (Ctrl+Shift+F / palette): open the content-search panel seeded from whatever the user
      // has highlighted — editor, agent transcript, or terminal (re-invoking while open re-seeds + refocuses).
      registerCommand(CommandIds.findInFiles, () => {
        seedSearch(selectedText());
        return toolPanels.open("search");
      }),
      // The panel's option toggles (searchPanelFocused-gated chords; visible-panel-gated here so a palette run
      // with the panel closed falls through instead of flipping hidden state).
      registerCommand(CommandIds.searchToggleMatchCase, () =>
        searchOpen() ? toggleSearchOption("caseSensitive") : false,
      ),
      registerCommand(CommandIds.searchToggleWholeWord, () =>
        searchOpen() ? toggleSearchOption("wholeWord") : false,
      ),
      registerCommand(CommandIds.searchToggleRegex, () =>
        searchOpen() ? toggleSearchOption("regex") : false,
      ),
      registerCommand(CommandIds.searchToggleGitignore, () =>
        searchOpen() ? toggleSearchOption("excludeGitignored") : false,
      ),
      // F4 / Shift+F4 step the last search's results from anywhere; they decline (fall through) with none.
      registerCommand(CommandIds.searchNextResult, (_args, { session }) =>
        stepSearchResult(session, 1),
      ),
      registerCommand(CommandIds.searchPrevResult, (_args, { session }) =>
        stepSearchResult(session, -1),
      ),

      ...(
        [
          [CommandIds.sourceEditBlock, "edit"],
          [CommandIds.sourceCommitEdit, "commit"],
          [CommandIds.sourceCancelEdit, "cancel"],
        ] as const
      ).map(([id, name]) =>
        registerCapturedCommand(id, ({ session }) => {
          const source = activeSourceEditor();
          const action = source?.session === session ? source.captureCommands()[name] : undefined;
          return () => action?.() ?? false;
        }),
      ),
      registerCapturedCommand(CommandIds.previewEditBlock, () => {
        const blocks = focusedBlockEditor();
        return () => blocks?.editFocused() ?? false;
      }),
      registerCapturedCommand(CommandIds.previewFinishBlock, () => {
        const blocks = focusedBlockEditor();
        return () => blocks?.finish() ?? false;
      }),
      registerCapturedCommand(CommandIds.previewShowOriginal, () => {
        const blocks = focusedBlockEditor();
        return () => blocks?.toggleOriginal() ?? false;
      }),
      registerCapturedCommand(CommandIds.previewHideChange, () => {
        const review = focusedPreviewReview();
        return () => review?.dismiss() ?? false;
      }),
      ...reviewCommandBindings(editor).map(([id, capture]) => registerCapturedCommand(id, capture)),
      editorCommands.register(),
      registerPrCommentCommands(),
      registerReviewHintCommands(() => focusPane(AGENT_PANE_KIND)),
      registerReviewItemCommands(editor.revealFile),
      ...tabCommandBindings(editor).map(([id, capture]) => registerCapturedCommand(id, capture)),
      registerCommand(CommandIds.newFile, (_args, { session }) => {
        if (session !== null) editor.newFile(session);
      }),
      // An open preview block keeps its native redo, which shares this chord on some platforms.
      registerCommand(CommandIds.zoomEmbed, (_args, { session }) =>
        focusedBlockEditor()?.editing === true ? false : zoomActiveEmbed(session),
      ),
      registerCommand(CommandIds.rotateMedia, (_args, { session }) =>
        runMediaAction(session, "rotate"),
      ),
      registerCommand(CommandIds.toggleMediaFullscreen, (_args, { session }) =>
        runMediaAction(session, "toggleFullscreen"),
      ),
      // Workspace/window menu commands always target the page-serving host, even while a remote session is active.
      ...registerWindowZoomCommands(),
      ...registerDesktopUpdateCommands(),
      registerCommand(CommandIds.openFolder, () =>
        NATIVE_SHELL ? publishMenuAction("open-folder") : false,
      ),
      registerCommand(CommandIds.openRecentWorkspace, (args) => {
        if (!NATIVE_SHELL) {
          return false;
        }
        const path = (args as { path?: unknown } | undefined)?.path;
        return typeof path === "string" && path.length > 0
          ? publishMenuAction("open-recent", path)
          : false;
      }),
      registerCommand(CommandIds.closeWindow, () =>
        NATIVE_SHELL ? publishMenuAction("close-window") : false,
      ),
      registerCommand(CommandIds.exit, () => {
        if (!NATIVE_SHELL) return false;
        const running = runningLocalBackground();
        if (running.length === 0) return publishMenuAction("exit");
        return confirmStopBackgroundWork(CommandIds.exit, running, runningLocalBackground).then(
          (choice) => {
            if (choice !== "keep") publishMenuAction("exit");
          },
        );
      }),
      // Open URL: a `url` arg (the terminal's "Open in Weavie" menu / Claude) opens it in a web tab directly;
      // no arg (the palette / $mod+O) prompts. "Open in Browser" opens the same URL in the OS browser instead.
      registerCommand(CommandIds.openUrl, (args, { session }) => {
        if (session === null) throw new Error("Select a session to open a URL.");
        const url = (args as { url?: unknown } | undefined)?.url;
        if (typeof url === "string" && url.length > 0) {
          openSourceTarget(session, url);
        } else {
          urlPrompt.open(session);
        }
      }),
      registerCommand(CommandIds.openUrlExternal, (args) => {
        const url = (args as { url?: unknown } | undefined)?.url;
        if (typeof url === "string" && url.length > 0) {
          openUrlExternal(url);
        }
      }),
      // Sessions (Ctrl+Shift+N / palette / the rail's "+"): modal on desktop, native surface on mobile.
      registerCommand(CommandIds.showSessions, openSessions),
      registerCommand(CommandIds.manageAcpAgents, () => openAcpRegistry(activeBackendId())),
      // Open Pull Request… (Ctrl+Shift+R / palette): pick a PR to check out as a session.
      registerCommand(CommandIds.openPr, (_args, { session }) => {
        if (session === null) return false;
        openPrPrompt.open(session);
      }),
      registerCommand(CommandIds.openCurrentPr, () => {
        const pullRequest = currentPullRequest();
        if (pullRequest === null) {
          return false;
        }
        openUrlExternal(pullRequest.url);
      }),
      // Diff Against… (Ctrl+Shift+D / palette): review the working tree against a ref. A 'ref' arg (Claude /
      // a keybinding) skips the prompt; the helpers are the same flow with their ref fixed.
      registerCommand(CommandIds.diffAgainst, (args, { session }) => {
        if (session === null) return false;
        const ref = (args as { ref?: unknown } | undefined)?.ref;
        if (typeof ref === "string" && ref.trim().length > 0) {
          diffAgainst(session, ref.trim());
        } else {
          diffAgainstPrompt.open(session);
        }
        return true;
      }),
      registerCommand(CommandIds.diffAgainstBranchBase, (_args, { session }) => {
        if (session !== null) openDiff(session, "diffAgainstBase", {});
        return true;
      }),
      registerCommand(CommandIds.diffAgainstParent, (_args, { session }) => {
        if (session !== null) diffAgainst(session, "HEAD^");
        return true;
      }),
      registerCommand(CommandIds.diffAgainstHead, (_args, { session }) => {
        if (session !== null) diffAgainst(session, "HEAD");
        return true;
      }),
      // Next / Previous Session (Ctrl+Tab / Ctrl+Shift+Tab, behind the editor-focused tab bindings): cycle the
      // rail, wrapping. stepSession returns false only when there's no chip to move to (empty rail, or a lone
      // active chip), so the chord falls through.
      registerCommand(CommandIds.nextSession, () => stepSession(1)),
      registerCommand(CommandIds.prevSession, () => stepSession(-1)),
      // Focus Session (programmatic; the notification click-through): bring a session to the foreground by
      // 'id' (+ optional 'backendId' and exact 'incarnation'). Declines an unknown or stale session.
      registerCommand(CommandIds.focusSession, (args) => {
        const a = args as { id?: unknown; backendId?: unknown; incarnation?: unknown } | undefined;
        if (typeof a?.id !== "string" || a.id.length === 0) {
          return false;
        }
        const backendId =
          typeof a.backendId === "string" && a.backendId.length > 0
            ? a.backendId
            : LOCAL_BACKEND_ID;
        const target = findSession(backendId, a.id);
        if (
          target === undefined ||
          (typeof a.incarnation === "string" &&
            (a.incarnation.length === 0 || target.owner?.address.incarnation !== a.incarnation))
        ) {
          return false;
        }
        void openSession(target);
        return true;
      }),
      // Ctrl+Shift+1–9 → switch to the Nth rail session. Returns false when there's none at that number (the
      // chord falls through); consumes the key when one exists, even if already active (then a no-op).
      registerCommand(CommandIds.selectSessionByIndex, (args) => {
        const index = Number((args as { index?: unknown } | undefined)?.index);
        if (!Number.isFinite(index)) {
          return false;
        }
        const target = railSessions()[index - 1];
        if (target === undefined) {
          return false;
        }
        void openSession(target);
        return true;
      }),
      // Interactive delete (rail menu / palette): opens the confirm dialog after the host classifies the
      // worktree. The raw delete (weavie.session.delete) is the programmatic/MCP path.
      registerCommand(CommandIds.deleteSessionPrompt, promptDeleteSession),
      registerCommand(CommandIds.reloadSessionPrompt, promptReloadSession),
      // Add a remote agent: an agent names it in the arguments, the palette and menus open the form.
      registerCommand(CommandIds.connectRemoteAgent, async (args) => {
        const agent = agentFromArgs(args);
        if (agent === null) {
          openRegisterAgent();
        } else {
          await addAgent(agent);
        }
      }),
      // Disconnect a remote agent: close its bridge and forget it. Declines a missing or blank name.
      registerCommand(CommandIds.disconnectRemoteAgent, (args) => {
        const name = (args as { agent?: unknown } | undefined)?.agent;
        if (typeof name !== "string" || name.length === 0) {
          return false;
        }
        removeAgent(name);
        return true;
      }),
    ];
    // Live-track the pane-hint setting so toggling editor.paneShortcutHints shows/hides the badges at once.
    const offEditorOptions = onEditorOptionsChanged((options) =>
      setShowPaneHints(options.paneShortcutHints),
    );
    const offKeybindings = installKeybindings();
    const offClipboardTrimming = installClipboardTrimming();
    // Double-tapping Shift mirrors $mod+P (Go to File) — a gesture the chord resolver can't express.
    const offDoubleShift = installDoubleShift(() => dispatchCommand(CommandIds.focusOmnibarFiles));
    const offAutoscroll = installMiddleClickAutoscroll();
    const offNativeApplicationMenu = installNativeApplicationMenu();

    // A browser tab can't read the clipboard programmatically, so terminal Paste (a clipboard read) is gated
    // off it in the command catalog — Ctrl+V there falls through to xterm's native paste instead. Session-static.
    setContext("browserShell", isBrowserHostedShell());

    // Track which pane holds focus (by click, Ctrl+N, or tab) for the active highlight, and publish it as a
    // `when`-context key so command guards (e.g. terminalFocused) can read it.
    const publishFocus = (element: Element | null): void => {
      const focus = paneFocusContext(element);
      const kind = typeof focus.focusedPane === "string" ? focus.focusedPane : null;
      setFocusedKind(kind);
      setToolFocused(focus.focusedTool !== null);
      // Remember the last real pane (survives focus moving to the omnibar / a dialog) as the fullscreen target.
      if (kind !== null) {
        switchPane(kind);
      }
      for (const [key, value] of Object.entries(focus)) {
        setContext(key, value);
      }
    };
    const onFocusIn = (event: FocusEvent): void => publishFocus(event.target as Element | null);
    // Recover pane focus when its focused control unmounts or hides; a frame lets a browser-driven move win.
    // Ordinary blur stays untouched, and compact mode avoids unexpectedly reopening the software keyboard.
    const onFocusOut = (event: FocusEvent): void => {
      const lost = event.target as Element | null;
      const kind = focusedKind();
      deferredFocus.schedule(selectedSession(), () => {
        if (document.activeElement !== document.body) {
          return;
        }
        const unavailable =
          lost !== null && (lost.isConnected === false || lost.closest("[hidden]") !== null);
        if (unavailable && kind !== null && !compact() && !hasTextSelection()) {
          focusPane(kind);
        }
        if (document.activeElement === document.body) {
          publishFocus(null);
        }
      });
    };
    document.addEventListener("focusin", onFocusIn);
    document.addEventListener("focusout", onFocusOut);
    // Plain DOM highlights (agent transcript, panels) as a search-seed source; Monaco and each xterm register
    // their own, since their selections never reach the document.
    const offDocumentSelection = trackDocumentSelection();

    onCleanup(() => {
      offEditorOptions();
      offKeybindings();
      offClipboardTrimming();
      offDoubleShift();
      offAutoscroll();
      offNativeApplicationMenu();
      for (const off of offCommands) {
        off();
      }
      document.removeEventListener("focusin", onFocusIn);
      document.removeEventListener("focusout", onFocusOut);
      offDocumentSelection();
      offSourceErrors();
      offViewBinding();
      editor.dispose();
    });
  });

  return (
    <div
      class="app"
      classList={{
        compact: compact(),
        "mobile-inbox": compact() && mobileSurface() === "inbox",
        "mobile-transition": mobileTransition() !== null,
        "mobile-transition-from-inbox": mobileTransition()?.source === "inbox",
        "mobile-transition-settling":
          mobileTransition() !== null && mobileTransition()?.phase !== "tracking",
        "mobile-transition-to-inbox": mobileTransition()?.target === "inbox",
        "mobile-transition-two-panes":
          mobileTransition() !== null &&
          mobileTransition()?.source !== "inbox" &&
          mobileTransition()?.target !== "inbox",
      }}
      style={`${mobileVisualViewportStyle()}${mobileTransitionStyle(mobileTransition()) ?? ""}`}
      onTransitionEnd={finishMobileTransition}
    >
      <Show when={compact()}>
        <div class="mobile-top-edge" aria-hidden="true" />
      </Show>
      <Show when={windowChrome()}>
        {(chrome) => (
          <>
            <TitleBar
              chrome={chrome()}
              maximized={windowMaximized()}
              focused={hostWindowFocused()}
              session={selectedSession()}
              index={selectedFileIndex()}
              root={indexRoot()}
              currentFile={currentFile()}
              onOpenFile={revealSelectedFile}
              symbols={editor.symbols}
            />
            <Show when={chrome().resizeHandles}>
              <ResizeFrame maximized={windowMaximized()} />
            </Show>
          </>
        )}
      </Show>
      <div class="app-body" ref={mobileCommandPull.scope}>
        <Show when={mobileCommandPull.hint()}>
          <div class="mobile-command-pull" role="status">
            {mobileCommandPull.hint()}
          </div>
        </Show>
        <SessionPanel
          sessions={railSessions()}
          inert={sessionsModalActive()}
          hasRemotes={remoteAgentRows().length > 0}
          onSwitch={(session) => void openSession(session)}
          onNew={openSessions}
          onToggleRemotes={toggleRemotePanel}
        />
        <MobileWorkspace
          surface={mobileSurface()}
          compact={compact()}
          modalOpen={sessionsModalActive() && confirmationRequest() === null}
          inboxActive={inboxActive()}
          sessions={sessions()}
          inboxOpening={inboxOpening()}
          onOpen={(session) => openFromInbox(() => openSession(session))}
          onCreate={(resolveSeed, backendId, providerId, repo, source) =>
            openFromInbox(async () => {
              const seed = await resolveSeed();
              if (seed === null) {
                return false;
              }
              setLastLocation(backendId);
              return createSessionAt(backendId, source, {
                repo,
                branch: seed.branch,
                base: seed.base,
                existing: seed.existing,
                folder: seed.folder,
                prompt: seed.prompt,
                attachments: seed.attachments,
                ...(seed.workflow === null ? {} : { workflow: seed.workflow, roles: seed.roles }),
                ...seed.agent,
                agentProviderId: providerId,
              });
            })
          }
          onManageAcp={openAcpRegistry}
          surfaceTitle={mobileSurfaceTitle}
          onDismiss={closeSessions}
          onSurface={navigateMobileSurface}
          onSwipeCancel={() => settleMobileTransition(false)}
          onSwipeCommit={() => settleMobileTransition(true)}
          onSwipeProgress={previewMobileSurface}
        />
        <div
          class="pane-area"
          inert={sessionsModalActive()}
          classList={{
            offline: activeBackendOffline(),
            fullscreen: desktopFullscreen(),
            "window-centered": desktopFullscreen() && fullscreenColumn.centerOnWindow(),
          }}
          style={fullscreenColumn.style()}
          on:touchstart={mobileBackSwipe.touchstart}
        >
          <LayoutView
            root={displayRoot()}
            renderPane={renderPane}
            onResize={onLayoutResize}
            floating={(kind) => isTool(kind) && toolPanels.floating(kind)}
          />
          <Show when={desktopFullscreen()}>
            <For each={["left", "right"]}>
              {(side) => (
                <div
                  class={`split-handle vertical fullscreen-edge ${side}`}
                  onPointerDown={fullscreenColumn.start}
                />
              )}
            </For>
          </Show>
          <Show when={activeBackendOffline()}>
            <output class="connection-banner">
              <span class="connection-spinner" aria-hidden="true" />
              <span>
                {activeBackendPhase() === "connecting" ? "Connecting to " : "Reconnecting to "}
                {connectionLabel()}…
              </span>
            </output>
          </Show>
          <Show
            when={sessions().find((session) => session.active && session.reloadRequired !== null)}
          >
            {(session) => <SessionReloadBar session={session()} />}
          </Show>
          <Show when={visibleBuildMismatch()}>
            {(mismatch) => (
              <output class="connection-banner connection-banner-error" role="alert">
                <span>
                  {connectionLabel()} runs build {mismatch().backend} — this client is{" "}
                  {mismatch().client}. Sessions there won't work until both run the same build.
                </span>
                <button
                  type="button"
                  class="toast-close connection-banner-close ui-icon-button"
                  aria-label="Dismiss build mismatch warning"
                  title="Dismiss build mismatch warning"
                  onClick={() => setBuildMismatchDismissed(true)}
                >
                  <X />
                </button>
              </output>
            )}
          </Show>
        </div>
        <Toasts
          toasts={toasts()}
          onDismiss={dismissToast}
          isLeaving={isLeaving}
          onPause={pauseToast}
          onResume={resumeToast}
        />
      </div>
      <Show when={openPrPrompt.owner()} keyed>
        {(session) => (
          <OpenPrPrompt
            session={session}
            onOpen={(target) => {
              openPrPrompt.close();
              setLastLocation(session.connection.id);
              // The fetch→checkout→seed request renders nothing for seconds; its correlated result clears this
              // spinner after selecting the exact new session, or replaces it with a keyed warning on failure.
              addToast(
                "busy",
                `Opening PR #${target.number}…`,
                openPrToastKey(session, target.number),
              );
              // The host resolves the PR's branch refs by number, then checks it out in the repo the reference names.
              openPullRequestIn(session, target);
            }}
            onCancel={openPrPrompt.close}
          />
        )}
      </Show>
      <Show when={diffAgainstPrompt.owner()} keyed>
        {(session) => (
          <DiffAgainstPrompt
            session={session}
            onPick={(ref) => {
              diffAgainstPrompt.close();
              diffAgainst(session, ref);
            }}
            onCancel={diffAgainstPrompt.close}
          />
        )}
      </Show>
      <Show when={credentialPromptOf(selectedSession())}>
        {(prompt) => (
          <CredentialPrompt
            prompt={prompt()}
            onClose={() => dismissCredentialPrompt(prompt().session)}
          />
        )}
      </Show>
      <Show when={scriptPicker()}>
        {(picker) => (
          <ChoicePicker
            picker={picker()}
            onPick={(id) => picker().settle(id)}
            onClose={() => picker().settle(null)}
          />
        )}
      </Show>
      <Show when={choicePickerOf(selectedSession())}>
        {(picker) => (
          <ChoicePicker
            picker={picker()}
            onPick={(id) => pickChoice(picker().session, id)}
            onClose={() => dismissChoicePicker(picker().session)}
          />
        )}
      </Show>
      <Show when={registerAgent()}>
        <RegisterAgentModal
          onClose={closeRegisterAgent}
          onAdded={(name) => {
            setRegisterAgent(null);
            // Preselect the just-added agent as the next prompt's location (it connected before onAdded fired).
            setLastLocation(agentBackendId(name));
            openSessions();
          }}
        />
      </Show>
      <Show when={acpRegistryOpen()}>
        <AcpRegistryModal
          initialBackendId={acpRegistryBackendId()}
          onClose={() => setAcpRegistryOpen(false)}
        />
      </Show>
      <Show when={remotePanelAnchor()}>
        {(anchor) => (
          <RemoteAgentsPanel
            agents={remoteAgentRows()}
            anchor={anchor()}
            onDisconnect={(name) => removeAgent(name)}
            onAddRemote={openRegisterAgent}
            onClose={() => setRemotePanelAnchor(null)}
          />
        )}
      </Show>
      <Show when={indexRoot() !== null && windowChrome() === null}>
        <button
          type="button"
          class="browser-toggle"
          onClick={toggleBrowser}
          title={`Files${keyHint(CommandIds.toggleFileBrowser)}`}
        >
          Files
        </button>
      </Show>
      <Suggestions session={selectedSession()} />
      <ThemePicker />
      <GettingStartedModal />
      <Show when={updateStateOf(activeBackendId()).restarting}>
        <UpdateOverlay />
      </Show>
      <Show when={contextMenu()}>
        {(m) => <ContextMenu menu={m()} onClose={() => setContextMenu(null)} />}
      </Show>
      <Show when={confirmationRequest()} keyed>
        {(req) => (
          <ConfirmDialog
            title={req.title}
            body={req.body}
            confirmLabel={req.confirmLabel}
            cancelLabel="Cancel"
            destructive={req.destructive === true}
            onConfirm={() => settleConfirmation(true)}
            onCancel={() => settleConfirmation(false)}
          />
        )}
      </Show>
      <Show when={urlPrompt.owner()} keyed>
        {(session) => (
          <UrlPrompt
            onSubmit={(url) => {
              urlPrompt.close();
              // The host resolves it: a source (Notion) renders natively; anything else comes back as a web tab.
              openSourceTarget(session, url);
            }}
            onCancel={urlPrompt.close}
          />
        )}
      </Show>
      <Show when={scratchNameReq()}>
        {(req) => (
          <SaveAsPrompt
            suggestedName={req().suggestedName}
            onSave={(name) => settleScratchName(name)}
            onCancel={() => settleScratchName(null)}
          />
        )}
      </Show>
      <Show when={reviseReq()}>
        {(req) => (
          <RevisePrompt
            lineCount={req().lineCount}
            onRevise={(instruction) => settleRevision(instruction)}
            onCancel={() => settleRevision(null)}
          />
        )}
      </Show>
      <FixPrompt />
      <RecreateSessionPrompt />
      <BackgroundStopPrompt />
      <UpdateRestartPrompt />
      <Show when={deleteReq()}>
        {(req) => (
          <DeleteSessionDialog
            label={req().label}
            state={req().state}
            branchless={req().branchless}
            changedFiles={req().changedFiles}
            changedCount={req().changedCount}
            openPullRequest={req().openPullRequest}
            onConfirm={confirmDeleteSession}
            onCancel={() => setDeleteReq(null)}
          />
        )}
      </Show>
      <EmbedLightbox state={zoomedEmbed} onStep={stepEmbedZoom} onClose={closeEmbedZoom} />
      {/* The blame popover for a clicked line annotation. Keyed so picking another line rebuilds it against
          the new target rather than leaving the previous commit's resources in place. */}
      <Show when={blameTarget()} keyed>
        {(target) => <BlamePopover target={target} />}
      </Show>
    </div>
  );
}
