import { type Accessor, batch, createMemo, createSignal } from "solid-js";
import type { AgentWorkflowVisitRow } from "../bridge";
import type { AgentConversationProjection } from "./AgentConversationProjection";
import type { AgentTranscriptEntry, AgentTranscriptSnapshot } from "./AgentPaneTranscriptTypes";
import { visitKey } from "./AgentWorkflowExtents";
import { type AgentWorkflowRailView, composeRail, foldableStages } from "./AgentWorkflowRail";
import { decisionGroup } from "./AgentWorkflowRailSteps";

/** A pane's workflow rail: which stages are folded and opened, and main's transcript with the rail drawn over it. */
export interface AgentWorkflowRailState {
  /** Main's transcript as drawn, each turn's work behind its line. */
  transcript: Accessor<AgentTranscriptSnapshot>;
  /** Main's rows as projected, before work is put behind lines, with the rail drawn over them. */
  raw: Accessor<AgentTranscriptSnapshot>;
  /** Holds back stages that become foldable while the reader has scrolled away, until they return. */
  holdFolds(held: boolean): void;
  /** Opens stage `visit` with the groups holding it, folding any other opened one, and returns its stage row id. */
  openStagePath(visit: string): string | undefined;
  /** Opens stage `visit` (`run/visit`) and the groups holding it, and asks the pane to show its row. */
  revealStage(visit: string): boolean;
  /** The stage row the pane was asked to show, once; null when none was. */
  takeStageReveal(): string | null;
  /** Opens the folded stage or decision `key`, folding any other opened one, or folds it again. */
  setStageOpen(key: string, open: boolean): void;
}

/** The views a rail composes over: each conversation's rows with each turn's work behind a line, and as projected. */
type RailSide = "transcript" | "rawTranscript";

/** The rail over `main`, folding finished stages while `foldStages` holds and drawing each of `stageViews` after its stage. */
export function createWorkflowRailState(
  main: AgentConversationProjection,
  foldStages: Accessor<boolean>,
  stageViews: Accessor<readonly AgentConversationProjection[]>,
  journal: () => AgentWorkflowRailView["journal"],
): AgentWorkflowRailState {
  const [opened, setOpened] = createSignal<ReadonlySet<string>>(new Set());
  const [reveal, setReveal] = createSignal<string | null>(null);
  // The stages folded: every foldable one unless the reader scrolled away; while they read further up, only those
  // already folded, so nothing the reader sees moves until they return.
  const [foldsHeld, setFoldsHeld] = createSignal(false);
  const folded = createMemo<ReadonlySet<string>>((before) => {
    if (!foldStages()) return new Set();
    const foldable = foldableStages(main.rawTranscript().entries);
    const next = foldsHeld() ? new Set([...before].filter((key) => foldable.has(key))) : foldable;
    return next.size === before.size && [...next].every((key) => before.has(key)) ? before : next;
  }, new Set());
  const compose = (side: RailSide) =>
    createMemo(() =>
      composeRail(main[side](), {
        folded: folded(),
        opened: opened(),
        journal: journal(),
        conversation: (visit) => {
          const key = visitKey(visit.run, visit.id);
          for (const view of stageViews()) {
            const own = view[side]();
            if (own.entries.some((entry) => entry.visit === key)) return own;
          }
          return null;
        },
      }),
    );
  const transcript = compose("transcript");
  const raw = compose("rawTranscript");
  const visitRows = () =>
    new Map(
      main
        .rawTranscript()
        .entries.flatMap((entry) =>
          entry.kind === "stage" && entry.workflowVisit
            ? [[visitKey(entry.workflowVisit.run, entry.workflowVisit.id), entry] as const]
            : [],
        ),
    );
  // One stage's output is open at a time: `key` and the groups holding it, of those folded now.
  const open = (key: string, rows: ReadonlyMap<string, AgentTranscriptEntry>): void => {
    const group = decisionGroup(key);
    const path = group === null ? [] : [key];
    for (let at = rows.get(group ?? key); at !== undefined; ) {
      const { run, id, parent }: AgentWorkflowVisitRow = at.workflowVisit!;
      path.push(visitKey(run, id));
      at = parent === 0 ? undefined : rows.get(visitKey(run, parent));
    }
    setOpened(new Set(path.filter((step) => folded().has(step))));
  };

  const openStagePath = (visit: string): string | undefined => {
    const rows = visitRows();
    const row = rows.get(visit);
    if (row === undefined) return undefined;
    open(visit, rows);
    return row.id;
  };

  return {
    openStagePath,
    transcript,
    raw,
    holdFolds: setFoldsHeld,
    revealStage(visit) {
      return batch(() => {
        const id = openStagePath(visit);
        if (id === undefined) return false;
        setReveal(id);
        return true;
      });
    },
    takeStageReveal() {
      const id = reveal();
      if (id !== null) setReveal(null);
      return id;
    },
    setStageOpen: (key, show) =>
      show
        ? open(key, visitRows())
        : setOpened((before) => new Set([...before].filter((step) => step !== key))),
  };
}
