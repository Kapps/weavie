import { observeElementOffset, type VirtualItem, type Virtualizer } from "@tanstack/solid-virtual";
import {
  type Accessor,
  batch,
  createEffect,
  createMemo,
  createSignal,
  on,
  onCleanup,
  onMount,
  untrack,
} from "solid-js";
import { isAutoscrolling } from "../chrome/middle-click-autoscroll";
import { registerCapturedCommand, registerCommand } from "../commands/registry";
import { CommandIds } from "../commands/types";
import { onFontsChanged } from "../fonts";
import { nextPaint } from "../next-paint";
import { createReadingAnchor } from "./AgentPaneAnchor";
import { createAgentPaneGesture } from "./AgentPaneGesture";
import type { createAgentPaneLayout } from "./AgentPaneLayout";
import type { AgentPaneModel } from "./AgentPaneModel";
import type { AgentTranscriptSnapshot } from "./AgentPaneTranscriptTypes";
import { createAgentPaneWheel } from "./AgentPaneWheel";
import { ownsPendingRequest } from "./AgentPendingRequests";
import { holdTranscript, withLivePending } from "./AgentTranscriptSnapshot";
import { cardFocusContext, type OwnedCard } from "./agent-cards";
import { ownedTarget } from "./agent-command-owner";
import { agentDisplay } from "./agent-display";

type PaneVirtualizer = Virtualizer<HTMLDivElement, HTMLDivElement>;

type ReadingMode = "following" | "reading" | { pinnedRow: string };

/** Where the reader was when the pane last unmounted. */
export interface AgentPaneScrollState {
  mode: ReadingMode;
  /** Distance from the bottom of the transcript to the bottom of the viewport. */
  offset: number;
  /** The output already seen when the reader left the latest activity. */
  seen: number;
  shown: AgentTranscriptSnapshot;
  topSeen: boolean;
  watchedId: string | null;
}

// The scroller is bottom-origin (column-reverse), so output arriving above the reader never moves what is on
// screen. The pane owns the scroll position: it tracks what it wrote and what scroll events report, and works
// out every correction from the virtualizer's measurements, so scrolling never reads layout.
export function createAgentPaneScroll(
  model: AgentPaneModel,
  body: Accessor<HTMLDivElement | undefined>,
  saved: AgentPaneScrollState | undefined,
  virtualizer: () => PaneVirtualizer,
  layout: () => ReturnType<typeof createAgentPaneLayout>,
) {
  const [mode, writeMode] = createSignal<ReadingMode>(saved?.mode ?? "following");
  const following = () => mode() === "following";
  const [seen, setSeen] = createSignal(saved?.seen ?? model.latestOutput());
  // The transcript a touch gesture is reading, held still until the gesture ends.
  const [held, setHeld] = createSignal<AgentTranscriptSnapshot | null>(
    saved !== undefined && saved.mode !== "following" ? saved.shown : null,
  );
  const [turnStartAbove, setTurnStartAbove] = createSignal(false);
  const [pinnedStage, setPinnedStage] = createSignal<string | null>(null);
  const shown = createMemo(() => {
    const frozen = held();
    return frozen === null
      ? model.turns.transcript()
      : withLivePending(frozen, model.turns.transcript());
  });
  // A reader who scrolled away keeps every stage they can see open until they return; the pane's own pin does not.
  createEffect(() => model.holdFolds(mode() === "reading"));
  onCleanup(() => model.holdFolds(false));
  // Each framed stage's head row and last row, by index.
  const frames = createMemo(() => {
    const { entries, entryIndexes } = shown();
    const last = new Map<string, number>();
    entries.forEach((entry, index) => {
      if (entry.railFrame) last.set(entry.railFrame.head, index);
    });
    return [...last].map(([head, end]) => ({ head, start: entryIndexes.get(head)!, end }));
  });
  const turnNavigable = createMemo(() => !shown().turnActive && shown().agentTurnStartId !== null);
  let position = saved?.offset ?? 0;
  const [atBottom, setAtBottom] = createSignal(position <= 1);
  // A fling the pane stopped: "hidden" while scrolling is off, then "settling" until the browser's next `scrollend`.
  let stopping: "hidden" | "settling" | null = null;
  let viewport = 0;
  // Whether the scroller has a layout. Hiding it keeps the last viewport, so the reader's place follows what arrives.
  let laidOut = false;
  let lineHeight = 0;
  // The latest reply the pin watches; one that arrives live while following starts with its top seen.
  let watchedId = saved?.watchedId ?? null;
  let topSeen = saved?.topSeen ?? false;
  let notifyOffset = (): void => {};

  const element = (): HTMLDivElement => body()!;
  const maxPosition = (): number => Math.max(0, virtualizer().getTotalSize() - viewport);
  const clamped = (to: number): number => Math.max(0, Math.min(maxPosition(), to));
  const nearBottom = (): boolean => position <= Math.ceil(lineHeight * 3);
  // Where a row read from its start is placed: below the viewport top, so what came before shows above it.
  const startLine = (): number => viewport * (1 - agentDisplay().replyStartOffset);
  const startOf = (row: VirtualItem): number => clamped(row.end - startLine());
  const anchor = createReadingAnchor(virtualizer, (id) => layout().rowOf(id), startOf);
  // The reader is moving the pane, so the pane doesn't write over them.
  const driving = (): boolean =>
    gesture.touching() || wheel.isActive() || isAutoscrolling(element());
  const measureLineHeight = (): void => {
    lineHeight = Number.parseFloat(getComputedStyle(element()).lineHeight);
  };

  const place = (to: number): void => {
    position = clamped(to);
    element().scrollTop = -position;
    updateNavigation();
  };

  const pickAnchor = (): void => anchor.pick(position, viewport);
  // Keeps the anchor where the reader sees it after the transcript below it changed size.
  const keepAnchor = (): void => {
    const to = anchor.target();
    if (to === null) {
      pickAnchor();
      return;
    }
    if (Math.abs(to - position) < 0.5) return;
    place(to);
    if (position !== to) pickAnchor();
    notifyOffset();
  };

  // Moves where the reader asked to go, so what is in view there is what stays still.
  const moveTo = (to: number): void => {
    place(to);
    if (!following()) pickAnchor();
    notifyOffset();
  };

  const syncHold = (): void => {
    const holding = gesture.touching() && !following();
    if (holding && held() === null) setHeld(untrack(() => holdTranscript(shown())));
    else if (!holding && held() !== null) setHeld(null);
  };
  const gesture = createAgentPaneGesture(body, syncHold, () => {
    if (stopping === "settling") stopping = null;
  });

  const latestReply = (): { index: number; id: string } | null => {
    const index = shown().latestResultIndex;
    return index === null ? null : { index, id: shown().entries[index]!.id };
  };

  const setMode = (next: ReadingMode): void => {
    // A pin can hold the latest row at the bottom until the reader moves away.
    if (next !== "following" && (following() || atBottom())) setSeen(untrack(model.latestOutput));
    if (next === mode()) return;
    if (next === "following") {
      // A reply already there when following begins pins only once its top has been back in view.
      watchedId = untrack(latestReply)?.id ?? null;
      topSeen = false;
    }
    if (next === "reading") pickAnchor();
    batch(() => {
      writeMode(next);
      syncHold();
    });
  };

  // A live reply whose top rises past its start line while following stops there, so it is read from its start. One
  // pushed past by the viewport shrinking (the composer, a keyboard) keeps following, bottom-anchored like a chat.
  const pin = (shrunk: boolean): void => {
    const reply = latestReply();
    const row = layout().rowAt(reply?.index ?? null);
    // Decided on the reply's measured size, never on its estimate.
    if (reply === null || row === undefined || !anchor.measuredThrough(row.index)) return;
    if (watchedId !== reply.id) {
      watchedId = reply.id;
      // One the history delivered was never followed from its start, so its top starts unseen.
      topSeen = reply.id === model.liveReplyId();
    }
    if (!model.live() || model.keyboardRequestKey() !== null || driving()) return;
    // A later turn's rows land under the reply before it, which is not read from its start again.
    if (model.overtakenReply(reply.id)) return;
    const start = startOf(row);
    if (start <= position) {
      if (row.end > position) topSeen = true;
      return;
    }
    if (shrunk) topSeen = false;
    if (!topSeen) return;
    setMode({ pinnedRow: reply.id });
    place(start);
    notifyOffset();
  };

  const updateNavigation = (): void => {
    setAtBottom(position <= 1);
    const row = layout().rowAt(shown().agentTurnStartIndex);
    setTurnStartAbove(turnNavigable() && row !== undefined && row.end > position + viewport + 1);
    // A stage is being read while its head is above the pane's top and its last row still reaches below it.
    const top = position + viewport;
    setPinnedStage(
      frames().find(({ start, end }) => {
        const head = layout().rowAt(start);
        const foot = layout().rowAt(end);
        return (
          head !== undefined && foot !== undefined && head.end > top + 1 && foot.start < top - 1
        );
      })?.head ?? null,
    );
  };

  let pendingReveal: string | null = null;
  let pinnedRequest: string | null = null;
  // After measurement keep the reader still, or bring a followed request or reply into view.
  const settle = (shrunk: boolean): void => {
    if (viewport === 0 || !element().isConnected) return;
    // A hidden pane renders no rows to measure, so it keeps the reader's place and decides the rest once shown.
    if (!laidOut) {
      if (mode() === "reading") keepAnchor();
      return;
    }
    if (pendingReveal !== null && following() && !driving()) {
      const snapshot = shown();
      const owner = snapshot.pendingRowIndexes.find((index) =>
        ownsPendingRequest(snapshot.entries[index]!, pendingReveal!),
      );
      const row = layout().rowAt(owner ?? null);
      if (row !== undefined && row.key === snapshot.entries[owner!]!.id) {
        pendingReveal = null;
        if (row.start >= position + viewport || row.end <= position) {
          pinnedRequest = String(row.key);
          setMode({ pinnedRow: pinnedRequest });
          place(startOf(row));
          notifyOffset();
        }
      }
    }
    const reading = mode();
    if (typeof reading === "object") {
      const row = layout().rowOf(reading.pinnedRow);
      // A pinned row that left the transcript, such as one inside a stage that folded, returns the pane to the latest.
      if (row === undefined) {
        setMode("following");
        if (!driving()) moveTo(0);
      } else if (!driving() && Math.abs(startOf(row) - position) >= 0.5) {
        place(startOf(row));
        notifyOffset();
      }
    } else if (virtualizer().getTotalSize() <= viewport) setMode("following");
    if (following()) pin(shrunk);
    else if (mode() === "reading") {
      if (gesture.touching() || isAutoscrolling(element())) pickAnchor();
      else keepAnchor();
    }
    updateNavigation();
  };

  // A scroll the pane didn't write is the reader moving: wheel, keys, touch, scrollbar, focus, or find.
  const observed = (to: number): void => {
    // The compositor can apply a stopped fling over the pane's own writes; no input drove that scroll.
    if (stopping === "hidden") return;
    if (stopping === "settling" && !driving()) {
      if (Math.abs(to - position) > 1) place(position);
      return;
    }
    stopping = null;
    // Layout only ever clamps toward the bottom, onto the top edge; a finger's scroll toward it can't land there.
    gesture.scrolled(
      () =>
        to > position + 0.5 ||
        (to < position - 0.5 && to < element().scrollHeight - element().clientHeight - 1),
    );
    if (Math.abs(to - position) <= 1) return;
    const towardLatest = to < position;
    position = clamped(to);
    setMode(!wheel.isActive() && towardLatest && nearBottom() ? "following" : "reading");
    if (!following()) pickAnchor();
    updateNavigation();
  };

  // Keep overflow hidden through a paint so the compositor stops the fling, then place again until it lands.
  const jump = (move: () => void): void => {
    const scroller = element();
    const stop = gesture.touching() && stopping !== "hidden";
    if (stop) {
      stopping = "hidden";
      scroller.style.overflowY = "hidden";
    }
    wheel.cancel();
    gesture.reset();
    move();
    if (!stop) return;
    void nextPaint().then(() => {
      scroller.style.overflowY = "";
      stopping = null;
      if (!scroller.isConnected || driving()) return;
      const before = scroller.scrollTop;
      place(position);
      // A write that moved the scroller ends in a scrollend.
      if (scroller.scrollTop !== before) stopping = "settling";
    });
  };

  const jumpToLatest = (): boolean => {
    // Asking for the latest output stops a reply already in view from pinning at its top.
    topSeen = false;
    if (following() && nearBottom()) return false;
    jump(() => {
      setMode("following");
      moveTo(0);
    });
    return true;
  };

  // Puts a row's top at its start line and keeps it there while the rows around it are measured.
  const reveal = (index: number): void => {
    const row = layout().rowAt(index);
    if (row === undefined) return;
    jump(() => {
      setMode("reading");
      place(startOf(row));
      anchor.hold(row, position, true);
      notifyOffset();
    });
  };

  const revealEntry = (id: string): void => {
    const index = shown().entryIndexes.get(id);
    if (index !== undefined) reveal(index);
  };

  const jumpToTurn = (): boolean => {
    const index = shown().agentTurnStartIndex;
    if (!turnNavigable() || index === null) return false;
    const previous = position;
    reveal(index);
    return Math.abs(position - previous) >= 1;
  };

  const wheel = createAgentPaneWheel(body, {
    scrollBy(delta) {
      const max = maxPosition();
      const to = position - delta;
      moveTo(to);
      if (delta < 0 && max > 0 && to >= max) return "start";
      return delta > 0 && to <= 0 ? "end" : null;
    },
    intent(delta) {
      if (delta < 0 || !following()) setMode("reading");
    },
    settled(delta) {
      if (delta > 0 && nearBottom()) setMode("following");
    },
    start: () => reveal(0),
    end: jumpToLatest,
    lineHeight: () => lineHeight,
    viewportHeight: () => viewport,
  });

  // New output while following lands at the bottom, unless the reader is moving.
  createEffect(
    on(
      [shown, model.latestOutput],
      () => {
        if (following() && position !== 0 && !driving()) moveTo(0);
      },
      { defer: true },
    ),
  );
  createEffect(on(turnNavigable, () => viewport > 0 && updateNavigation()));
  // A request needs the user, so it releases the automatic pin; a position the reader chose is kept.
  createEffect(
    on(model.keyboardRequestKey, (key) => {
      const reading = mode();
      if (typeof reading === "object" && (key !== null || reading.pinnedRow === pinnedRequest))
        jumpToLatest();
      pinnedRequest = null;
      pendingReveal = following() ? key : null;
      if (pendingReveal !== null && viewport > 0) settle(false);
    }),
  );

  // Play Results reveals a reply that may mount only afterwards; the reply takes the play when it is on the page.
  const [playOwed, setPlayOwed] = createSignal<string | null>(null);

  onMount(() => {
    onCleanup(onFontsChanged(measureLineHeight));
    const register = (id: string, run: () => boolean) =>
      onCleanup(
        registerCommand(id, (_args, context) => context.session === model.session && run()),
      );
    register(CommandIds.agentJumpToTurn, jumpToTurn);
    register(CommandIds.agentJumpToLatest, jumpToLatest);
    register(CommandIds.playAgentResults, () => {
      // The side conversation the user is in plays its own reply; with none to play, Results does.
      const owned = ownedTarget<OwnedCard>(cardFocusContext);
      if (owned?.session === model.session && owned.play?.()) return true;
      const { entries, latestResultIndex } = model.turns.transcript();
      const id = latestResultIndex === null ? null : entries[latestResultIndex]!.id;
      if (id === null) return false;
      revealEntry(id);
      setPlayOwed(id);
      return true;
    });
    onCleanup(
      registerCapturedCommand(CommandIds.agentJumpToWorking, ({ session }) => {
        if (session !== model.session) return () => false;
        const active = document.activeElement;
        const stripRow = active?.getAttribute("data-walkthrough-request-row");
        const focused =
          stripRow && body()?.closest(".agent-surface")?.contains(active) ? stripRow : undefined;
        return (args) => {
          const target = args && typeof args === "object" && "rowId" in args ? args.rowId : focused;
          const id = target ?? model.working()?.entryId;
          if (typeof id !== "string") return false;
          if (target !== undefined) setHeld(null);
          if (!shown().entryIndexes.has(id)) return false;
          revealEntry(id);
          if (target !== undefined)
            void nextPaint().then(() =>
              body()
                ?.querySelector<HTMLButtonElement>(
                  `[data-transcript-entry="${CSS.escape(id)}"] .agent-card-toggle`,
                )
                ?.focus({ preventScroll: true }),
            );
          return true;
        };
      }),
    );
  });

  const readFromRow = (id: string): void => {
    const row = layout().rowOf(id);
    if (row === undefined) return;
    wheel.cancel();
    setMode("reading");
    anchor.hold(row, position, false);
  };

  // Holds `element` rather than the row's top; the row's height may not change, so the hold applies now.
  const readAt = (id: string, element: HTMLElement, change: () => void): void => {
    const row = element.closest<HTMLElement>(".agent-virtual-row")!;
    const offset = (): number =>
      element.getBoundingClientRect().top - row.getBoundingClientRect().top;
    const before = offset();
    readFromRow(id);
    change();
    anchor.shift(offset() - before);
    keepAnchor();
  };

  return {
    following,
    readFromRow,
    readAt,
    beforeFindingSwitch(id: string): void {
      if (atBottom()) jumpToLatest();
      else readFromRow(id);
    },
    /** Whether entry `id` is owed a play; taking it clears the debt. */
    takePlay(id: string): boolean {
      if (playOwed() !== id) return false;
      setPlayOwed(null);
      return true;
    },
    holding: () => held() !== null,
    jumpToLatest,
    jumpToTurn,
    revealFinding(request: { id: string; automatic: boolean }): void {
      if (request.automatic) {
        if (
          mode() === "reading" ||
          driving() ||
          element().contains(document.activeElement) ||
          model.keyboardRequestKey() !== null
        )
          return;
        setMode({ pinnedRow: request.id });
        settle(false);
      } else revealEntry(request.id);
    },
    revealEntry,
    shown,
    turnNavigable,
    turnStartAbove,
    /** The stage row whose head is held at the pane's top, or null. */
    pinnedStage,
    noteMeasured: anchor.noteMeasured,
    forgetMeasured: anchor.forget,
    unseen: (): boolean => !following() && !atBottom() && model.latestOutput() !== seen(),
    observeOffset(instance: PaneVirtualizer, notify: (offset: number, scrolling: boolean) => void) {
      notifyOffset = () => notify(position, instance.isScrolling);
      return observeElementOffset(instance, (offset, scrolling) => {
        // The idle callback repeats the last event's offset, which may predate a layout correction.
        if (scrolling) observed(-offset);
        notify(position, scrolling);
      });
    },
    /** The rendered rows were mounted, measured, or changed, which can move what is below the reader. */
    onLayout: (): void => settle(false),
    /**
     * The viewport's height, from a resize observer; a resized viewport keeps its bottom edge, like a chat, except
     * that a reply placed to be read from its start stays on its start line.
     */
    onResize(height: number): void {
      if (height === 0) {
        laidOut = false;
        return;
      }
      const returning = !laidOut;
      laidOut = true;
      const resized = height !== viewport;
      const shrunk = height < viewport;
      viewport = height;
      measureLineHeight();
      if (resized && mode() === "reading" && !anchor.placed()) pickAnchor();
      // A remount shows the transcript as the reader left it, then applies what arrived once the viewport is known.
      syncHold();
      settle(shrunk);
      // A write made while the scroller had no layout never reached it.
      if (returning) place(position);
    },
    scrollTo: moveTo,
    snapshot: (): AgentPaneScrollState => ({
      mode: mode(),
      offset: position,
      seen: seen(),
      shown: untrack(() => holdTranscript(shown())),
      topSeen,
      watchedId,
    }),
  };
}
