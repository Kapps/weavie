import { createVirtualizer, type VirtualItem } from "@tanstack/solid-virtual";
import { ArrowDown, ArrowUp } from "lucide-solid";
import {
  batch,
  createEffect,
  createSignal,
  type JSX,
  onCleanup,
  onMount,
  Show,
  untrack,
} from "solid-js";
import { setContext } from "../commands/context";
import { liveKeyLabel } from "../commands/keys-live";
import { registerCommand } from "../commands/registry";
import { CommandIds } from "../commands/types";
import { nextPaint } from "../next-paint";
import { estimateEntrySize } from "./AgentPaneEstimate";
import { createAgentPaneLayout, observedRowHeight } from "./AgentPaneLayout";
import { type AgentPaneScrollState, createAgentPaneScroll } from "./AgentPaneScroll";
import { AgentStageEntry } from "./AgentRailEntry";
import { AgentTranscript } from "./AgentTranscript";
import { AgentRowContext } from "./agent-row-context";
import { leaveAsideFinding } from "./finding-target";
import { toggleMember } from "./nested-expansion";
import type { AgentPaneModel } from "./pane-store";
import { transcriptRowClasses } from "./transcript-row";

interface ViewportSnapshot extends AgentPaneScrollState {
  expandedDetails: ReadonlySet<string>;
  generation: number;
  measurements: VirtualItem[];
  width: number;
}

const viewports = new WeakMap<AgentPaneModel, ViewportSnapshot>();
const scrollNavigationRevealWidth = 40;
const scrollNavigationOverlayScrollbarClearance = 12;
const scrollNavigationScrollbarGap = 4;

function AgentScrollNavigationButton(props: {
  commandId: string;
  edge: "start" | "latest";
  label: string;
  newOutput: boolean;
  run: () => boolean;
  title: string;
}): JSX.Element {
  const title = (): string => {
    const key = liveKeyLabel(props.commandId);
    return key === "" ? props.title : `${props.title} (${key})`;
  };

  return (
    <button
      type="button"
      aria-label={props.label}
      class={`agent-scroll-nav-button agent-scroll-nav-${props.edge}`}
      classList={{ "agent-scroll-nav-new-output": props.newOutput }}
      title={title()}
      onClick={() => props.run()}
      // A tap that stops momentum produces no click on iOS, so a finger lifted over the button acts.
      onTouchEnd={(event) => {
        const touch = event.changedTouches[0];
        if (touch === undefined) return;
        event.preventDefault();
        const bounds = event.currentTarget.getBoundingClientRect();
        if (
          touch.clientX >= bounds.left &&
          touch.clientX <= bounds.right &&
          touch.clientY >= bounds.top &&
          touch.clientY <= bounds.bottom
        ) {
          props.run();
        }
      }}
    >
      <Show when={props.newOutput}>
        <span>New output</span>
      </Show>
      {/* Alone, the arrow centres in the button; beside the label it centres on the text. */}
      <span
        class="agent-scroll-nav-icon"
        classList={{ "ui-icon": props.newOutput }}
        aria-hidden="true"
      >
        <Show when={props.edge === "start"} fallback={<ArrowDown />}>
          <ArrowUp />
        </Show>
      </span>
    </button>
  );
}

export function AgentTranscriptViewport(props: {
  compact: boolean;
  model: AgentPaneModel;
  onJumpToLatest: (jump: () => boolean) => void;
  providerName: string;
}): JSX.Element {
  let body: HTMLDivElement | undefined;
  const generation = props.model.generation();
  const stored = viewports.get(props.model);
  const saved = stored?.generation === generation ? stored : undefined;
  for (const id of saved?.expandedDetails ?? []) {
    props.model.setActivityExpanded(id, true);
  }
  const [expandedDetails, setExpandedDetails] = createSignal<ReadonlySet<string>>(
    saved?.expandedDetails ?? new Set(),
  );
  const [scrollEdgeHovered, setScrollEdgeHovered] = createSignal(false);
  const [shortTranscript, setShortTranscript] = createSignal(false);
  const [scrollbarInlineSize, setScrollbarInlineSize] = createSignal(0);
  const [touchNavigationActive, setTouchNavigationActive] = createSignal(false);
  const scroll = createAgentPaneScroll(
    props.model,
    () => body,
    saved,
    () => virtualizer,
    () => layout,
  );
  props.onJumpToLatest(scroll.jumpToLatest);
  const layout = createAgentPaneLayout(
    scroll.shown,
    () => virtualizer,
    scroll.forgetMeasured,
    props.model.cardChanges,
    scroll.holding,
  );
  const virtualizer = createVirtualizer<HTMLDivElement, HTMLDivElement>({
    get count() {
      return layout.count();
    },
    get getItemKey() {
      return layout.itemKey();
    },
    get rangeExtractor() {
      return layout.rangeExtractor();
    },
    getScrollElement: () => body ?? null,
    estimateSize: (index) => estimateEntrySize(layout.entryAt(index)),
    initialMeasurementsCache: saved?.shown === scroll.shown() ? saved.measurements : [],
    initialOffset: saved?.offset ?? 0,
    // A row is measured by its resize observer, after layout; registering it keeps the size it has.
    measureElement: (element, entry, instance) => {
      if (entry !== undefined) scroll.noteMeasured(element.dataset.transcriptEntry!);
      return observedRowHeight(element, entry, instance);
    },
    observeElementOffset: scroll.observeOffset,
    overscan: 4,
    scrollToFn: scroll.scrollTo,
  });
  // The pane keeps the reader still from these measurements; the virtualizer never corrects the position.
  virtualizer.shouldAdjustScrollPositionOnItemSizeChange = () => false;
  const latestTurnWork = () =>
    scroll.shown().entries.findLast((entry) => entry.kind === "turn-work");
  createEffect(() => setContext("agentTurnWorkAvailable", latestTurnWork() !== undefined));
  onCleanup(() => setContext("agentTurnWorkAvailable", false));
  onCleanup(
    registerCommand(CommandIds.toggleTurnWork, (args, context) => {
      if (context.session !== props.model.session) return false;
      const explicit = args && typeof args === "object" && "rowId" in args ? args.rowId : undefined;
      const focused =
        document.activeElement?.closest<HTMLElement>("[data-agent-turn-work]")?.dataset
          .agentTurnWork;
      const id = explicit ?? focused ?? latestTurnWork()?.id;
      if (typeof id !== "string") return false;
      const row = scroll.shown().entries[scroll.shown().entryIndexes.get(id) ?? -1];
      if (row?.kind !== "turn-work") return false;
      if (explicit === undefined) scroll.revealEntry(id);
      scroll.readFromRow(id);
      props.model.turns.toggle(id, !row.updatesOpen);
      if (explicit === undefined)
        void nextPaint().then(() =>
          body
            ?.querySelector<HTMLButtonElement>(
              `[data-agent-turn-work="${CSS.escape(id)}"] .agent-turn-toggle`,
            )
            ?.focus({ preventScroll: true }),
        );
      return true;
    }),
  );
  createEffect(() => setContext("agentTurnNavigable", scroll.turnNavigable()));
  createEffect(() => {
    const citation = props.model.readers.peek()?.anchor.citation;
    const id = citation?.closest<HTMLElement>("[data-transcript-entry]")?.dataset.transcriptEntry;
    if (id && body?.contains(citation!)) untrack(() => scroll.readFromRow(id));
  });
  createEffect(() => {
    const asked = props.model.findingNavigation.takeReveal();
    if (asked !== null)
      untrack(() => {
        if (!asked.automatic) leaveAsideFinding(props.model.session);
        scroll.revealFinding(asked);
      });
  });
  createEffect(() => {
    const id = props.model.takeStageReveal();
    if (id !== null) untrack(() => scroll.revealEntry(id));
  });
  onCleanup(() => setContext("agentTurnNavigable", false));
  onMount(() => {
    const element = body!;
    if (saved !== undefined && saved.width !== element.clientWidth) {
      virtualizer.measure();
    }
    const observer = new ResizeObserver(([entry]) => {
      setScrollbarInlineSize(element.offsetWidth - element.clientWidth);
      const height = entry!.contentRect.height;
      setShortTranscript(height <= 100);
      scroll.onResize(height);
    });
    observer.observe(element);
    onCleanup(() => observer.disconnect());
  });
  onCleanup(() => {
    viewports.set(props.model, {
      ...scroll.snapshot(),
      expandedDetails: new Set(expandedDetails()),
      generation,
      measurements: virtualizer.takeSnapshot(),
      width: body!.clientWidth,
    });
  });

  const updateScrollEdgeHover = (event: PointerEvent & { currentTarget: HTMLDivElement }): void => {
    const bounds = event.currentTarget.getBoundingClientRect();
    setScrollEdgeHovered(event.clientX >= bounds.right - scrollNavigationRevealWidth);
  };

  const revealTouchNavigation = (event: PointerEvent): void => {
    if (event.pointerType === "touch") {
      setTouchNavigationActive(true);
    }
  };

  return (
    <section class="agent-body-wrap" aria-label="Agent conversation">
      <div
        class="agent-body agent-transcript-scroller"
        ref={body}
        tabindex="0"
        onPointerDown={revealTouchNavigation}
        onPointerLeave={() => setScrollEdgeHovered(false)}
        onPointerMove={updateScrollEdgeHover}
      >
        <AgentTranscript
          compact={props.compact}
          entryAt={layout.entryAt}
          entryForKey={layout.entryForKey}
          expandedDetails={expandedDetails()}
          keyboardRequestKey={props.model.keyboardRequestKey()}
          onLayout={scroll.onLayout}
          onUpdatesToggle={(ownerId, entryId, open) =>
            batch(() => {
              scroll.readFromRow(ownerId);
              props.model.setActivityExpanded(entryId, open);
            })
          }
          onDetailsToggle={(entryId, open) =>
            batch(() => {
              props.model.setActivityExpanded(entryId, open);
              setExpandedDetails((current) => toggleMember(current, entryId, open));
            })
          }
          providerName={props.providerName}
          readFromRow={scroll.readFromRow}
          readAt={scroll.readAt}
          beforeFindingSwitch={scroll.beforeFindingSwitch}
          takePlay={scroll.takePlay}
          revealEntry={scroll.revealEntry}
          session={props.model.session}
          transcript={scroll.shown()}
          virtualizer={virtualizer}
        />
      </div>
      <Show
        when={(() => {
          const id = scroll.pinnedStage();
          return id === null
            ? undefined
            : scroll.shown().entries[scroll.shown().entryIndexes.get(id)!];
        })()}
      >
        {(stage) => (
          <div
            class="agent-row agent-rail-pinned"
            classList={transcriptRowClasses(stage(), undefined)}
            style={`right: ${scrollbarInlineSize()}px`}
          >
            <AgentRowContext.Provider
              value={{
                rowId: stage().id,
                reveal: scroll.revealEntry,
                // Folding from the pinned head brings the stage's row to where the reader is.
                read: () => scroll.revealEntry(stage().id),
                readAt: (_element, change) => {
                  scroll.revealEntry(stage().id);
                  change();
                },
                beforeFindingSwitch: () => {},
                takePlay: () => false,
              }}
            >
              <AgentStageEntry entry={stage()} session={props.model.session} pinned={true} />
            </AgentRowContext.Provider>
          </div>
        )}
      </Show>
      <div
        class="agent-scroll-nav"
        classList={{
          "agent-scroll-nav-short": shortTranscript(),
          "agent-scroll-nav-edge-hovered": scrollEdgeHovered(),
          "agent-scroll-nav-touch-active": touchNavigationActive(),
        }}
        style={`right: ${
          Math.max(scrollbarInlineSize(), scrollNavigationOverlayScrollbarClearance) +
          scrollNavigationScrollbarGap
        }px`}
      >
        <Show when={scroll.turnNavigable() && scroll.turnStartAbove()}>
          <AgentScrollNavigationButton
            commandId={CommandIds.agentJumpToTurn}
            edge="start"
            label="Jump to turn"
            newOutput={false}
            run={scroll.jumpToTurn}
            title="Jump to the start of this agent turn"
          />
        </Show>
        <Show when={!scroll.following()}>
          <AgentScrollNavigationButton
            commandId={CommandIds.agentJumpToLatest}
            edge="latest"
            label="Jump to latest"
            newOutput={scroll.unseen()}
            run={scroll.jumpToLatest}
            title="Scroll to the latest activity and follow it"
          />
        </Show>
      </div>
    </section>
  );
}
