import {
  type Accessor,
  batch,
  createComputed,
  createEffect,
  createMemo,
  createSignal,
  on,
  onCleanup,
  type Signal,
} from "solid-js";
import type { AgentAnchor, AgentPaneUpdate, ClientSession } from "../bridge";
import { AgentConversationProjection } from "./AgentConversationProjection";
import { clearAgentInputDrafts } from "./AgentInputDrafts";
import { cardOf, dashboardEntryId, findingsUpdatedSincePrompt, isCard } from "./AgentPaneBlocks";
import {
  AgentPaneConversationRows,
  type ConversationRows,
  conversationKey,
} from "./AgentPaneConversationRows";
import type {
  AgentActivityStep,
  AgentTranscriptEntry,
  AgentTranscriptSnapshot,
} from "./AgentPaneTranscriptTypes";
import type { ThoughtDisplay } from "./AgentThoughtPresentation";
import { sameItems } from "./AgentTranscriptSnapshot";
import { createTurnPresentation } from "./AgentTurnPresentation";
import type { ProgressDisplay } from "./AgentUpdatePresentation";
import { visitKey } from "./AgentWorkflowExtents";
import { stageTurn } from "./AgentWorkflowRail";
import { type AgentWorkflowRailState, createWorkflowRailState } from "./AgentWorkflowRailState";
import type { CollapsibleCard } from "./agent-cards";
import { type AgentPlanIdentity, latestCompletedPlan } from "./agent-plan";
import { createCardPresses } from "./card-presses";
import { createConceptWalkthroughs } from "./concept-walkthroughs";
import { createFindingNavigation } from "./finding-navigation";
import { createFindingReaders, isFindingEvent } from "./finding-readers";
import { submittedPrompts } from "./prompt-history";
import type { PendingRequest, PendingRequestKind } from "./turn-progress";

export type { AgentSectionLabel } from "./AgentPaneTranscriptTypes";

export interface AgentPaneModel
  extends Omit<AgentWorkflowRailState, "transcript" | "raw" | "openStagePath"> {
  readonly cardChanges: Accessor<readonly { id: string; delta: number }[]>;
  readonly generation: Accessor<number>;
  readonly history: Accessor<readonly string[]>;
  /** Whether the host's stored transcript has fully loaded. */
  readonly historyComplete: Accessor<boolean>;
  readonly interruptible: Accessor<boolean>;
  readonly keyboardApprovalId: Accessor<string | null>;
  readonly keyboardRequestKey: Accessor<string | null>;
  /** Counts published changes to the latest row, the output a reader away from the bottom hasn't seen. */
  readonly latestOutput: Accessor<number>;
  readonly latestPlan: Accessor<AgentPlanIdentity | null>;
  /** Whether the transcript is receiving live output rather than only history. */
  readonly live: Accessor<boolean>;
  /** The latest reply's id when a live message delivered it rather than the loaded history. */
  readonly liveReplyId: Accessor<string | null>;
  readonly pendingLegacyImageCount: Accessor<number>;
  readonly pendingRequestKind: Accessor<PendingRequestKind | null>;
  readonly session: ClientSession;
  readonly transcript: Accessor<AgentTranscriptSnapshot>;
  readonly turns: ReturnType<typeof createTurnPresentation>;
  readonly turnActive: Accessor<boolean>;
  /** What is working: main's turn, or the newest working side conversation when main is idle. */
  readonly working: Accessor<AgentWorking | null>;
  /** Main's turn alone, for a surface that main answers. */
  readonly mainWorking: Accessor<AgentWorking | null>;
  /** Whether reply `id` is a conversation's last from before the turn it now works on. */
  overtakenReply(id: string): boolean;
  conversation(id: string): AgentTranscriptEntry | undefined;
  /** Dashboard `dashboardId`'s card in one conversation, tracked reactively. */
  dashboard(conversationId: string | null, dashboardId: string): AgentTranscriptEntry | undefined;
  /** Block `blockId`'s entry in one conversation, loose or in a dashboard, tracked reactively. */
  block(conversationId: string | null, blockId: string): AgentTranscriptEntry | undefined;
  /** The expanded cards, in transcript order; a side conversation's own dashboards follow it. */
  readonly cards: Accessor<readonly AgentTranscriptEntry[]>;
  /** Retained subagent conversations, independent of transcript placement. */
  readonly subagents: Accessor<readonly AgentTranscriptEntry[]>;
  readonly conceptWalkthroughs: ReturnType<typeof createConceptWalkthroughs>;
  /** The side conversations asked from walkthroughs, which their walkthrough draws in place of the transcript. */
  readonly questions: Accessor<readonly WalkthroughQuestion[]>;
  /** The primary conversation's findings by block id, changing only when one is pinned or leaves. */
  readonly findings: Accessor<ReadonlyMap<string, AgentTranscriptEntry>>;
  readonly readers: ReturnType<typeof createFindingReaders>;
  readonly findingNavigation: ReturnType<typeof createFindingNavigation>;
  /** Whether finding `entry` was pinned again since the user last spoke in its conversation. */
  findingUpdated(entry: AgentTranscriptEntry): boolean;
  setActivityExpanded(id: string, expanded: boolean): void;
  /** Collapses or expands `card` at once, until the host records it; the result takes the press back. */
  pressCard(card: CollapsibleCard, collapsed: boolean): () => void;
  /** Whether card `entry` shows collapsed: the user's press while the host has yet to record it, else what it recorded. */
  collapsed(entry: AgentTranscriptEntry): boolean;
  /** The live activity step with transcript item id `itemId`, in the transcript or a nested one. */
  activityStep(itemId: string): AgentActivityStep | undefined;
}

/** A side conversation asked from a place in a walkthrough, about the text selected there. */
export interface WalkthroughQuestion {
  anchor: AgentAnchor;
  entry: AgentTranscriptEntry;
  height: Signal<number | null>;
}

export interface MutableAgentPaneModel extends AgentPaneModel {
  /** Applies live output; `changes` are the messages it changed, or none to rebuild every conversation. */
  publish(rows: AgentPaneConversationRows, changes: AgentPaneUpdate[]): void;
  /** Applies the loaded history. */
  load(rows: AgentPaneConversationRows): void;
  setHistoryComplete(complete: boolean): void;
  /** Marks the transcript as receiving live output, which history loading never clears. */
  noteLive(): void;
  reset(): void;
}

/** Work in progress in a pane; `card` names the side conversation doing it, null for main's turn. */
export interface AgentWorking {
  readonly turnId: string | null;
  readonly card: string | null;
  /** The main transcript's row holding that card. */
  readonly entryId: string | null;
  /** What that conversation waits on the user for, or null while it works. */
  readonly pending: PendingRequestKind | null;
  readonly startedAt: number | null;
}

export function createAgentPaneModel(
  session: ClientSession,
  thoughtDisplay: Accessor<ThoughtDisplay>,
  progressDisplay: Accessor<ProgressDisplay>,
  /** Whether a workflow run's finished stages fold to their rows. */
  foldStages: Accessor<boolean>,
): MutableAgentPaneModel {
  const [cardChanges, setCardChanges] = createSignal<readonly { id: string; delta: number }[]>([]);
  const [generation, setGeneration] = createSignal(0);
  const [latestOutput, setLatestOutput] = createSignal(0);
  const [history, setHistory] = createSignal<readonly string[]>([]);
  const [historyComplete, setHistoryComplete] = createSignal(false);
  const [live, setLive] = createSignal(false);
  const [liveReplyId, setLiveReplyId] = createSignal<string | null>(null);
  let latestReplyId: string | null = null;
  const [latestPlan, setLatestPlan] = createSignal<AgentPlanIdentity | null>(null);
  const [pendingLegacyImageCount, setPendingLegacyImageCount] = createSignal(0);
  const [request, setRequest] = createSignal<PendingRequest | null>(null);
  const [interruptible, setInterruptible] = createSignal(false);
  const sameWork = {
    equals: (a: AgentWorking | null, b: AgentWorking | null) =>
      a === b ||
      (a !== null &&
        b !== null &&
        a.turnId === b.turnId &&
        a.card === b.card &&
        a.entryId === b.entryId &&
        a.pending === b.pending &&
        a.startedAt === b.startedAt),
  };
  const [working, setWorking] = createSignal<AgentWorking | null>(null, sameWork);
  const [mainWorking, setMainWorking] = createSignal<AgentWorking | null>(null, sameWork);
  const [subagents, setSubagents] = createSignal<readonly AgentTranscriptEntry[]>([]);
  // The conversations a workflow owns, which its rail draws after their stages' rows and never as cards.
  const [stageViews, setStageViews] = createSignal<readonly AgentConversationProjection[]>([], {
    equals: sameItems,
  });
  const [questions, setQuestions] = createSignal<readonly WalkthroughQuestion[]>([], {
    equals: (a, b) =>
      a.length === b.length && a.every((question, index) => question.entry === b[index]!.entry),
  });
  const questionHeights = new Map<string, Signal<number | null>>();
  // A rewind rebuilds the conversation views. Only complete history can retire a missing question.
  createComputed(() => {
    if (!historyComplete()) return;
    const live = new Set(questions().map((question) => question.height));
    for (const [key, height] of questionHeights) {
      if (!live.has(height)) questionHeights.delete(key);
    }
  });
  const conceptWalkthroughs = createConceptWalkthroughs();
  const expanded = new Set<string>();
  const presses = createCardPresses();
  const main = new AgentConversationProjection(expanded, thoughtDisplay, progressDisplay);
  let primaryTurn: string | null = null;
  const rail = createWorkflowRailState(main, foldStages, stageViews);
  const readers = createFindingReaders(session, historyComplete);
  const findingNavigation = createFindingNavigation(session, main.transcript, rail.openStagePath);
  const views = new Map<string, AgentConversationProjection>([["", main]]);
  onCleanup(() => {
    for (const view of views.values()) view.dispose();
  });
  const byId = new Map<
    string,
    ReturnType<typeof createSignal<AgentConversationProjection | undefined>>
  >();
  const membership = (id: string) => {
    let cell = byId.get(id);
    if (cell === undefined) {
      cell = createSignal<AgentConversationProjection>();
      byId.set(id, cell);
    }
    return cell;
  };
  const pending = new Map<string, { request: PendingRequest; index: number }>();
  const active = new Set<string>();
  let source = new AgentPaneConversationRows([]);
  let outputChanged = false;
  let pendingChanged = false;
  let resized = new Map<string, number>();

  const viewFor = (scope: ConversationRows): AgentConversationProjection => {
    let view = views.get(scope.key);
    if (view === undefined) {
      view = new AgentConversationProjection(expanded, thoughtDisplay, progressDisplay);
      views.set(scope.key, view);
    }
    view.bind(scope.marker, () => anchorTurn(scope));
    if (scope.marker?.conversationId) {
      const cell = membership(scope.marker.conversationId);
      if (cell[0]() !== view) {
        cell[1](view);
        if (scope.marker.type === "subagent-started")
          setSubagents((entries) => [...entries, view.linked]);
      }
    }
    return view;
  };

  const project = (scope: ConversationRows, changes: AgentPaneUpdate[]): void => {
    const view = viewFor(scope);
    const cards = new Map<AgentPaneUpdate, AgentTranscriptEntry>();
    const indexes = [...scope.indexes];
    for (const child of scope.cards) {
      // A question asked from a walkthrough is drawn there, never in its container's transcript, and a stage's
      // own conversation on its run's rail.
      if (child.marker?.anchor || isStageConversation(child)) continue;
      cards.set(child.marker!, viewFor(child).linked);
      indexes.push(child.markerIndex);
    }
    const rows =
      scope.cards.size === 0
        ? source.rows(scope)
        : indexes.sort((a, b) => a - b).map((index) => source.messages[index]!);
    const height = view.estimatedHeight;
    const before = view.transcript().entries.at(-1);
    const status = view.card()?.status;
    view.publish(
      rows,
      changes,
      cards,
      scope.parent?.marker?.type === "subagent-started"
        ? (scope.parent.marker.summary ?? null)
        : null,
      scope.marker,
    );
    conceptWalkthroughs.project(scope, source.messages, view.card()?.asideActive === true);
    resizeAncestors(scope, view.estimatedHeight - height);
    outputChanged ||=
      scope.marker?.type !== "subagent-started" &&
      (before !== view.transcript().entries.at(-1) || status !== view.card()?.status);
    if (view.request === null) pendingChanged = pending.delete(scope.key) || pendingChanged;
    else {
      const index = scope.indexes.findLast(
        (index) =>
          source.messages[index]?.requestId === view.request!.requestId &&
          source.messages[index]?.type.endsWith("-requested"),
      )!;
      const before = pending.get(scope.key);
      pendingChanged ||= before?.index !== index || before.request.key !== view.request.key;
      pending.set(scope.key, { request: view.request, index });
    }
    if (view.active || view.card()?.asideActive === true) active.add(scope.key);
    else active.delete(scope.key);
    if (scope.key === "") {
      primaryTurn = rows.findLast((message) => message.type === "turn-started")?.turnId ?? null;
      setHistory(submittedPrompts(rows));
      setLatestPlan(latestCompletedPlan(rows));
      setPendingLegacyImageCount(countPendingLegacyImages(rows));
    }
  };

  const resizeAncestors = (scope: ConversationRows, delta: number): void => {
    if (scope.container === null || scope.marker?.type === "subagent-started") return;
    let child = scope;
    while (child.container !== null && child.container.key !== "") {
      const parent = viewFor(child.container);
      const before = parent.estimatedHeight;
      parent.childResized(viewFor(child).linked.id, delta);
      delta = parent.estimatedHeight - before;
      child = child.container;
    }
    const id = viewFor(child).linked.id;
    resized.set(id, (resized.get(id) ?? 0) + delta);
  };

  const retainRequests = (scope: ConversationRows): void => {
    for (let child = scope; child.container !== null; child = child.container) {
      if (child.marker?.type === "subagent-started") break;
      const parent = viewFor(child.container);
      const before = parent.estimatedHeight;
      parent.setCardPending(
        viewFor(child).linked.id,
        viewFor(child).transcript().pendingRowIndexes.length > 0,
      );
      resizeAncestors(child.container, parent.estimatedHeight - before);
    }
  };

  const sideOf = (scope: ConversationRows | null): ConversationRows | null => {
    for (let side = scope; side !== null; side = side.parent)
      if (side.marker?.type === "side-conversation-started") return side;
    return null;
  };

  // The latest row of stage conversation `side` that is in a stage, of turn `turn` when given.
  const stageRow = (side: ConversationRows, turn: string | undefined) =>
    viewFor(side)
      .rawTranscript()
      .entries.findLast(
        (entry) => entry.visit !== undefined && (turn === undefined || entry.turnId === turn),
      );

  // The turn a card's line is drawn in: for a stage conversation's subagent the stage's turn that started it, else
  // its anchor in main.
  const anchorTurn = (scope: ConversationRows): string | undefined => {
    const side = sideOf(scope);
    if (side !== null && side !== scope && isStageConversation(side)) {
      let low = 0;
      let high = side.indexes.length;
      while (low < high) {
        const middle = (low + high) >> 1;
        if (side.indexes[middle]! < scope.markerIndex) low = middle + 1;
        else high = middle;
      }
      while (low > 0 && !source.messages[side.indexes[low - 1]!]!.turnId) low -= 1;
      const row =
        low > 0 ? stageRow(side, source.messages[side.indexes[low - 1]!]!.turnId!) : undefined;
      if (row !== undefined) return stageTurn(row.visit!, row.turnId);
    }
    return scope.marker?.anchorTurnId ?? undefined;
  };

  const cardWorking = (
    side: ConversationRows,
    pending: PendingRequestKind | null,
  ): AgentWorking => {
    const card = viewFor(side).card()!;
    if (isStageConversation(side)) {
      // A stage's own conversation is named by its stage's row on the rail.
      const last = stageRow(side, undefined);
      const visit = last?.visit;
      const stage = transcript().entries.find(
        (entry) =>
          entry.workflowVisit !== undefined &&
          visitKey(entry.workflowVisit.run, entry.workflowVisit.id) === visit,
      );
      if (stage !== undefined)
        return {
          turnId: stageTurn(visit!, last!.turnId),
          card: stage.label,
          entryId: stage.id,
          pending,
          startedAt: card.asideStartedAt ?? null,
        };
    }
    let row = side;
    while (row.container !== null && row.container.key !== "") row = row.container;
    return {
      turnId: side.marker?.anchorTurnId ?? null,
      card: card.label,
      entryId: viewFor(row).linked.id,
      pending,
      startedAt: card.asideStartedAt ?? null,
    };
  };

  // Main's turn, and the pane's: the conversation that owns the newest pending request, else main's turn, else
  // the newest working card.
  const publishWorking = (): void => {
    let asked: [string, { request: PendingRequest; index: number }] | undefined;
    for (const candidate of pending)
      if (asked === undefined || candidate[1].index > asked[1].index) asked = candidate;
    const asker = asked === undefined ? null : sideOf(source.get(asked[0]));
    const kind = asked?.[1].request.kind ?? null;
    const own = main.active
      ? {
          turnId: primaryTurn,
          card: null,
          entryId: null,
          pending: asker === null ? kind : null,
          startedAt: main.startedAt,
        }
      : null;
    setMainWorking(own);
    if (asker !== null && active.has(asker.key)) return void setWorking(cardWorking(asker, kind));
    if (own !== null) return void setWorking(own);
    let newest: ConversationRows | null = null;
    for (const key of active) {
      const side = sideOf(source.get(key));
      if (side !== null && side.key === key && side.markerIndex > (newest?.markerIndex ?? -1))
        newest = side;
    }
    setWorking(newest === null ? null : cardWorking(newest, null));
  };

  const apply = (
    rows: AgentPaneConversationRows,
    changes: AgentPaneUpdate[],
    live: boolean,
  ): void =>
    batch(() => {
      outputChanged = false;
      pendingChanged = changes.length === 0;
      resized = new Map();
      source = rows;
      if (
        !changes.length ||
        changes.some((row) => isFindingEvent(row) || row.type === "item-retracted")
      ) {
        readers.publish(source.messages, live);
      }
      if (changes.length === 0) {
        conceptWalkthroughs.clearHistory();
        setSubagents([]);
        pending.clear();
        active.clear();
        for (const cell of byId.values()) cell[1](undefined);
        for (const [key, view] of views) {
          if (source.conversations.has(key)) continue;
          view.dispose();
          views.delete(key);
        }
        const reconstruct = (scope: ConversationRows): void => {
          for (const child of scope.cards) reconstruct(child);
          project(scope, []);
        };
        reconstruct(source.get(""));
        for (const scope of source.conversations.values()) retainRequests(scope);
      } else {
        const changed = new Map<ConversationRows, AgentPaneUpdate[]>();
        for (const message of changes) {
          const scope = source.get(conversationKey(message));
          const own = changed.get(scope) ?? [];
          own.push(message);
          changed.set(scope, own);
        }
        const affected = new Set([...changed.keys(), ...source.placements]);
        const depth = (scope: ConversationRows): number => {
          let count = 0;
          for (let parent = scope.container; parent !== null; parent = parent.container) count++;
          return count;
        };
        for (const scope of [...affected].sort((left, right) => depth(right) - depth(left)))
          project(scope, source.placements.has(scope) ? [] : (changed.get(scope) ?? []));
        for (const scope of affected) retainRequests(scope);
      }
      source.placements.clear();
      setStageViews([...source.conversations.values()].filter(isStageConversation).map(viewFor));
      setQuestions(
        [...source.get("").cards].flatMap((scope) => {
          const anchor = scope.marker?.anchor;
          if (!anchor) return [];
          let height = questionHeights.get(scope.key);
          if (height === undefined) {
            height = createSignal<number | null>(null);
            questionHeights.set(scope.key, height);
          }
          return [{ anchor, entry: viewFor(scope).linked, height }];
        }),
      );
      setCardChanges([...resized].map(([id, delta]) => ({ id, delta })));
      if (pendingChanged) {
        let latest: { request: PendingRequest; index: number } | undefined;
        for (const candidate of pending.values())
          if (latest === undefined || candidate.index > latest.index) latest = candidate;
        setRequest(latest?.request ?? null);
      }
      setInterruptible(active.size > 0);
      publishWorking();
      if (outputChanged) setLatestOutput((count) => count + 1);
      findingNavigation.sync(live);
      const { entries, latestResultIndex } = main.transcript();
      const replyId = latestResultIndex === null ? null : entries[latestResultIndex]!.id;
      if (replyId !== latestReplyId) {
        latestReplyId = replyId;
        setLiveReplyId(live ? replyId : null);
      }
    });

  createEffect(
    on(
      createMemo(() => [thoughtDisplay(), progressDisplay()]),
      () => apply(source, [], false),
      { defer: true },
    ),
  );

  const collapsed = (entry: AgentTranscriptEntry): boolean => {
    const card = isCard(entry) ? (cardOf(entry) as CollapsibleCard | null) : null;
    return (card && presses.collapsed(card)) ?? entry.asideCollapsed === true;
  };
  // The transcript as drawn: main's, with its workflow run's rail composed over it, then each turn's work behind its line.
  const transcript = rail.transcript;
  const turns = createTurnPresentation(rail.raw, progressDisplay, subagents, working);

  const transcriptOf = (conversationId: string | null): AgentTranscriptSnapshot | undefined =>
    conversationId === null ? main.transcript() : membership(conversationId)[0]()?.transcript();
  const expandedCards = (snapshot: AgentTranscriptSnapshot): AgentTranscriptEntry[] =>
    snapshot.cardIndexes.flatMap((index) => {
      const card = snapshot.entries[index]!;
      if (collapsed(card)) return [];
      if (card.walkthroughRequest) return [card];
      const nested = card.conversation?.transcript();
      return [card, ...(nested === undefined ? [] : expandedCards(nested))];
    });

  const findings = createMemo(
    () =>
      new Map(
        findingNavigation
          .rows()
          .filter((entry) => entry.block?.kind === "finding")
          .map((entry) => [entry.block!.id, entry]),
      ),
    new Map<string, AgentTranscriptEntry>(),
    {
      equals: (a, b) =>
        a.size === b.size && [...a].every(([id, entry]) => b.get(id)?.id === entry.id),
    },
  );
  const model: MutableAgentPaneModel = {
    findings,
    readers,
    turns,
    findingNavigation,
    findingUpdated(entry) {
      if (entry.block?.kind !== "finding") return false;
      const transcript = transcriptOf(entry.conversationId ?? null);
      return transcript !== undefined && findingsUpdatedSincePrompt(transcript).has(entry.block.id);
    },
    cardChanges,
    subagents,
    questions,
    conceptWalkthroughs,
    generation,
    history,
    historyComplete,
    interruptible,
    latestOutput,
    latestPlan,
    live,
    liveReplyId,
    pendingLegacyImageCount,
    session,
    working,
    mainWorking,
    overtakenReply: (id) =>
      main.overtakenReply() === id || stageViews().some((view) => view.overtakenReply() === id),
    transcript,
    turnActive: () => main.transcript().turnActive,
    pendingRequestKind: () => request()?.kind ?? null,
    keyboardRequestKey: () => request()?.key ?? null,
    keyboardApprovalId: () => (request()?.kind === "approval" ? request()!.requestId : null),
    publish: (rows, changes) => {
      apply(rows, changes, true);
      // After the projection, so a press gives way only once the card reads what the host recorded.
      if (changes.length === 0) presses.forget();
      else for (const message of changes) presses.recorded(message);
    },
    pressCard: presses.press,
    collapsed,
    load: (rows) => {
      apply(rows, [], false);
      presses.forget();
    },
    conversation(id) {
      return membership(id)[0]()?.linked;
    },
    dashboard(conversationId, dashboardId) {
      const snapshot = transcriptOf(conversationId);
      const index = snapshot?.entryIndexes.get(dashboardEntryId(conversationId, dashboardId));
      return index === undefined ? undefined : snapshot!.entries[index];
    },
    block(conversationId, blockId) {
      for (const entry of transcriptOf(conversationId)?.entries ?? []) {
        for (const block of entry.kind === "dashboard" ? entry.asideEntries! : [entry]) {
          if (block.block?.id === blockId && block.block.kind !== "finding") return block;
        }
      }
      return undefined;
    },
    // The strip lists the cards the reader can see, so none from a folded stage.
    cards: () => expandedCards(transcript()),
    setHistoryComplete(complete) {
      batch(() => {
        setHistoryComplete(complete);
        if (!complete) setLive(false);
      });
    },
    noteLive: () => setLive(true),
    reset() {
      conceptWalkthroughs.clearSubmissions();
      presses.forget();
      expanded.clear();
      turns.reset();
      apply(new AgentPaneConversationRows([]), [], false);
      clearAgentInputDrafts(session);
      setGeneration((value) => value + 1);
    },
    activityStep(itemId) {
      for (const view of views.values()) {
        const step = view.activityStep(itemId);
        if (step !== undefined) return step;
      }
      return undefined;
    },
    holdFolds: rail.holdFolds,
    revealStage: rail.revealStage,
    takeStageReveal: rail.takeStageReveal,
    setStageOpen: rail.setStageOpen,
    setActivityExpanded(id, expanded) {
      for (const [key, view] of views) {
        const before = view.estimatedHeight;
        if (!view.setExpanded(id, expanded)) continue;
        resized = new Map();
        resizeAncestors(source.get(key), view.estimatedHeight - before);
        setCardChanges([...resized].map(([id, delta]) => ({ id, delta })));
        break;
      }
    },
  };
  return model;
}

function countPendingLegacyImages(messages: readonly AgentPaneUpdate[]): number {
  let count = 0;
  for (const message of messages) {
    if (message.type === "user-image") {
      if (message.status === "attached") {
        count += 1;
      } else if (message.status === "submitted") {
        count = Math.max(0, count - 1);
      }
    }
  }
  return count;
}

function isStageConversation(scope: ConversationRows): boolean {
  return scope.marker?.type === "side-conversation-started" && scope.marker.category === "workflow";
}
