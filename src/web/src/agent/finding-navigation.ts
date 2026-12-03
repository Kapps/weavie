import { type Accessor, batch, createMemo, createSignal } from "solid-js";
import type { AgentBlock, ClientSession } from "../bridge";
import { findingRowsOf, latestFindingPrompt } from "./AgentPaneBlocks";
import type { AgentTranscriptEntry, AgentTranscriptSnapshot } from "./AgentPaneTranscriptTypes";
import { agentBlock, findingOpen, findingSeen, findingShown } from "./block-store";

/** Whether a finding row has anything under its title. */
export function findingHasBody(row: AgentTranscriptEntry, block: AgentBlock): boolean {
  const finding = block.finding;
  return !!(
    row.findingUpdate ||
    finding?.say ||
    finding?.points?.length ||
    finding?.path ||
    finding?.chart ||
    finding?.table ||
    finding?.detail
  );
}

/** The index of the finding row findings card `card` shows: the one last shown, else its first. */
export function shownIndex(session: ClientSession, card: AgentTranscriptEntry): number {
  const id = findingShown(session, card.id)[0]();
  return Math.max(
    0,
    card.findingRows!.findIndex((row) => row.id === id),
  );
}

/** Shows row `index` of findings card `card`, counting the row it leaves and the row it shows as seen. */
export function showFindingRow(
  session: ClientSession,
  card: AgentTranscriptEntry,
  index: number,
): void {
  const rows = card.findingRows!;
  const leaving = rows[shownIndex(session, card)];
  const row = rows[Math.min(Math.max(index, 0), rows.length - 1)]!;
  batch(() => {
    if (leaving !== undefined) findingSeen(session, leaving.id)[1](true);
    findingSeen(session, row.id)[1](true);
    findingShown(session, card.id)[1](row.id);
  });
}

/** Whether row `index` of findings card `card` has never been shown: it arrived while another was. */
export function unseenFindingRow(
  session: ClientSession,
  card: AgentTranscriptEntry,
  index: number,
): boolean {
  return (
    index !== shownIndex(session, card) && !findingSeen(session, card.findingRows![index]!.id)[0]()
  );
}

/**
 * The reading position among the main transcript's findings cards, independent of keyboard focus: the card last
 * pressed, focused or stepped, else the latest, and within each card the row it shows.
 */
export function createFindingNavigation(
  session: ClientSession,
  transcript: Accessor<AgentTranscriptSnapshot>,
) {
  const cards = createMemo(() => transcript().entries.filter((entry) => entry.findingRows));
  const rows = createMemo(() => findingRowsOf(transcript().entries));
  const [selected, setSelected] = createSignal<string | null>(null);
  const cardOf = (id: string | null) =>
    id === null
      ? undefined
      : cards().find((card) => card.id === id || card.findingRows!.some((row) => row.id === id));
  const card = createMemo(() => cardOf(selected()) ?? cards().at(-1));
  const current = createMemo(() => {
    const shown = card();
    return shown === undefined ? undefined : shown.findingRows![shownIndex(session, shown)];
  });
  const expandable = createMemo(() => {
    const entry = current();
    const ref = entry?.findingUpdate ?? entry?.block;
    if (!entry || !ref) return false;
    const block = agentBlock(session, ref.key)?.block;
    return !!block && findingHasBody(entry, block);
  });
  const firstAfterPrompt = createMemo(() => {
    const { entries } = transcript();
    const prompt = latestFindingPrompt(entries);
    return entries.find((entry, index) => index > prompt && entry.findingRows)?.id ?? null;
  });
  let first: string | null = null;
  const [reveal, setReveal] = createSignal<{ id: string; automatic: boolean } | null>(null);
  /** Makes the card holding row or card `id` the current one. */
  const select = (id: string) => setSelected(cardOf(id)?.id ?? null);
  const showRow = (shown: AgentTranscriptEntry, index: number) => {
    const rows = shown.findingRows!;
    const leaving = rows[shownIndex(session, shown)];
    const row = rows[Math.min(Math.max(index, 0), rows.length - 1)]!;
    batch(() => {
      if (leaving && leaving !== row) findingOpen(session, leaving.id)[1](false);
      findingOpen(session, row.id)[1](true);
      showFindingRow(session, shown, index);
      setSelected(shown.id);
      setReveal({ id: shown.id, automatic: false });
    });
  };

  return {
    cards,
    rows,
    card,
    current,
    select,
    expandable,
    /** Shows finding row `id` in its card and asks for that card's row. */
    show(id: string): boolean {
      const shown = cardOf(id);
      if (shown === undefined) return false;
      showRow(
        shown,
        shown.findingRows!.findIndex((row) => row.id === id),
      );
      return true;
    },
    takeReveal() {
      const request = reveal();
      if (request !== null) setReveal(null);
      return request;
    },
    sync(live: boolean) {
      const next = firstAfterPrompt();
      if (next === first && (selected() === null || cardOf(selected()))) return;
      first = next;
      setSelected(first);
      setReveal(live && first !== null ? { id: first, automatic: true } : null);
    },
    /** Whether card `id` shows its first row, or its last, in `direction`. */
    edge(id: string, direction: 1 | -1): boolean {
      const shown = cardOf(id);
      if (shown === undefined) return true;
      const index = shownIndex(session, shown);
      return direction < 0 ? index === 0 : index === shown.findingRows!.length - 1;
    },
    /** Shows the current card's previous or next row, stopping at its first and last. */
    step(direction: 1 | -1): boolean {
      const shown = card();
      if (shown === undefined) return false;
      showRow(shown, shownIndex(session, shown) + direction);
      return true;
    },
    toggle(): boolean {
      const entry = current();
      if (!entry || !expandable()) return false;
      findingOpen(session, entry.id)[1]((open) => !open);
      setReveal({ id: card()!.id, automatic: false });
      return true;
    },
  };
}
