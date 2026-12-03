import { type Accessor, batch, createMemo, createSignal } from "solid-js";
import type { AgentBlock, ClientSession } from "../bridge";
import { findingRowsOf, latestFindingPrompt } from "./AgentPaneBlocks";
import type { AgentTranscriptEntry, AgentTranscriptSnapshot } from "./AgentPaneTranscriptTypes";
import { agentBlock, findingOpen } from "./block-store";

export function findingEvidence(entry: AgentTranscriptEntry, block: AgentBlock) {
  const finding = block.finding;
  return entry.findingUpdate || finding?.path || finding?.chart || finding?.table || finding?.detail
    ? finding
    : null;
}

/** The reading position among the main transcript's pins and correction rows, independent of keyboard focus. */
export function createFindingNavigation(
  session: ClientSession,
  transcript: Accessor<AgentTranscriptSnapshot>,
) {
  const rows = createMemo(() => findingRowsOf(transcript().entries));
  const [selected, select] = createSignal<string | null>(null);
  const current = createMemo(() => rows().find((entry) => entry.id === selected()));
  const expandable = createMemo(() => {
    const entry = current();
    const ref = entry?.findingUpdate ?? entry?.block;
    if (!entry || !ref) return false;
    const block = agentBlock(session, ref.key)?.block;
    return !!block && !!findingEvidence(entry, block);
  });
  const firstAfterPrompt = createMemo(() => {
    const { entries } = transcript();
    const prompt = latestFindingPrompt(entries);
    const card = entries.findIndex(
      (entry, index) => index > prompt && entry.findingRows !== undefined,
    );
    return card < 0 ? null : (entries[card]!.findingRows![0]?.id ?? null);
  });
  let first: string | null = null;
  const [reveal, setReveal] = createSignal<{ id: string; automatic: boolean } | null>(null);
  const show = (id: string) => {
    select(id);
    setReveal({ id, automatic: false });
  };

  return {
    rows,
    current,
    select,
    expandable,
    show,
    takeReveal() {
      const request = reveal();
      if (request !== null) setReveal(null);
      return request;
    },
    sync(live: boolean) {
      const next = firstAfterPrompt();
      if (next === first && (selected() === null || current())) return;
      first = next;
      select(first);
      setReveal(live && first !== null ? { id: first, automatic: true } : null);
    },
    /** Whether the row has no finding beyond it in that direction. */
    edge(id: string, direction: 1 | -1): boolean {
      const all = rows();
      return all[direction < 0 ? 0 : all.length - 1]?.id === id;
    },
    step(direction: 1 | -1): boolean {
      const all = rows();
      if (!all.length) return false;
      const index = all.findIndex((entry) => entry.id === selected());
      const from = index < 0 && direction < 0 ? all.length : index;
      const entry = all[Math.min(Math.max(from + direction, 0), all.length - 1)]!;
      batch(() => {
        const previous = all[index];
        if (previous && previous !== entry) findingOpen(session, previous.id)[1](false);
        findingOpen(session, entry.id)[1](true);
        show(entry.id);
      });
      return true;
    },
    toggle(): boolean {
      const entry = current();
      if (!entry || !expandable()) return false;
      findingOpen(session, entry.id)[1]((open) => !open);
      show(entry.id);
      return true;
    },
  };
}
