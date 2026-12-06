import { type Accessor, batch, createMemo, createSignal } from "solid-js";
import type { AgentWorkflowVisitRow } from "../bridge";
import type { AgentConversationProjection } from "./AgentConversationProjection";
import type { AgentTranscriptEntry, AgentTranscriptSnapshot } from "./AgentPaneTranscriptTypes";
import { visitKey } from "./AgentWorkflowExtents";
import { composeRail, foldableStages } from "./AgentWorkflowRail";

/** A pane's workflow rail: which stages are folded and opened, and main's transcript with the rail drawn over it. */
export interface AgentWorkflowRailState {
  /** Main's transcript as drawn, each turn's work behind its line. */
  transcript: Accessor<AgentTranscriptSnapshot>;
  /** Main's rows as projected, before work is put behind lines, with the rail drawn over them. */
  raw: Accessor<AgentTranscriptSnapshot>;
  /** Holds back stages that become foldable while the pane is read away from its bottom, until it follows again. */
  holdFolds(held: boolean): void;
  /** Opens stage `visit` (`run/visit`) and the groups holding it, and asks the pane to show its row. */
  revealStage(visit: string): boolean;
  /** The stage row the pane was asked to show, once; null when none was. */
  takeStageReveal(): string | null;
  /** Opens or folds again the folded stage `visit` (`run/visit`). */
  setStageOpen(visit: string, open: boolean): void;
}

/** The views a rail composes over: each conversation's rows with each turn's work behind a line, and as projected. */
type RailSide = "transcript" | "rawTranscript";

/** The rail over `main`, folding finished stages while `foldStages` holds and drawing each of `stageViews` after its stage. */
export function createWorkflowRailState(
  main: AgentConversationProjection,
  foldStages: Accessor<boolean>,
  stageViews: Accessor<readonly AgentConversationProjection[]>,
): AgentWorkflowRailState {
  const [opened, setOpened] = createSignal<ReadonlySet<string>>(new Set());
  const [reveal, setReveal] = createSignal<string | null>(null);
  // The stages folded: every foldable one while the pane follows its bottom; while it is read further up, only those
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
  const toggle = (keys: readonly string[], open: boolean) =>
    setOpened((before) => {
      const after = new Set(before);
      for (const key of keys) {
        if (open) after.add(key);
        else after.delete(key);
      }
      return after;
    });

  return {
    transcript,
    raw,
    holdFolds: setFoldsHeld,
    revealStage(visit) {
      const rows = new Map(
        main
          .rawTranscript()
          .entries.flatMap((entry) =>
            entry.workflowVisit
              ? [[visitKey(entry.workflowVisit.run, entry.workflowVisit.id), entry]]
              : [],
          ),
      );
      const row = rows.get(visit);
      if (row === undefined) return false;
      // Only what is folded now opens, so a stage still working folds as usual once it finishes.
      const keys: string[] = [];
      for (let at: AgentTranscriptEntry | undefined = row; at !== undefined; ) {
        const { run, id, parent }: AgentWorkflowVisitRow = at.workflowVisit!;
        if (folded().has(visitKey(run, id))) keys.push(visitKey(run, id));
        at = parent === 0 ? undefined : rows.get(visitKey(run, parent));
      }
      batch(() => {
        toggle(keys, true);
        setReveal(row.id);
      });
      return true;
    },
    takeStageReveal() {
      const id = reveal();
      if (id !== null) setReveal(null);
      return id;
    },
    setStageOpen: (visit, open) => toggle([visit], open),
  };
}
