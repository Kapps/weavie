import { type Accessor, batch, createMemo, createSignal } from "solid-js";
import type { AgentBlock, ClientSession } from "../bridge";
import { findingRowsOf, latestFindingPrompt } from "./AgentPaneBlocks";
import type { AgentTranscriptEntry, AgentTranscriptSnapshot } from "./AgentPaneTranscriptTypes";
import { findingSeen, findingShown } from "./block-store";

/** Whether a finding row has anything under its title. */
export function findingHasBody(row: AgentTranscriptEntry, block: AgentBlock): boolean {
  const finding = block.finding;
  return !!(
    row.findingUpdate ||
    block.evidenceUnavailable ||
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
  openStagePath: (visit: string) => void,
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
  const latestAfterPrompt = createMemo(() => {
    const { entries } = transcript();
    const prompt = latestFindingPrompt(entries);
    return entries.findLast((entry, index) => index > prompt && entry.findingRows)?.id ?? null;
  });
  let latest: string | null = null;
  const [reveal, setReveal] = createSignal<{ id: string; automatic: boolean } | null>(null);
  // Focus Finding owes focus to a card that may mount only once revealed; the card takes it when it can.
  const [focusOwed, setFocusOwed] = createSignal<string | null>(null);
  /** Makes the card holding row or card `id` the current one. */
  const select = (id: string) => setSelected(cardOf(id)?.id ?? null);
  const showRow = (shown: AgentTranscriptEntry, index: number) => {
    batch(() => {
      showFindingRow(session, shown, index);
      setSelected(shown.id);
    });
  };

  const focusCard = (shown: AgentTranscriptEntry) =>
    batch(() => {
      if (shown.visit !== undefined) openStagePath(shown.visit);
      setReveal({ id: shown.id, automatic: false });
      setFocusOwed(shown.id);
    });

  return {
    cards,
    rows,
    card,
    current,
    select,
    /** Shows finding row `id` in its card and asks for that card's row. */
    show(id: string): boolean {
      const shown = cardOf(id);
      if (shown === undefined) return false;
      showRow(
        shown,
        shown.findingRows!.findIndex((row) => row.id === id),
      );
      focusCard(shown);
      return true;
    },
    takeReveal() {
      const request = reveal();
      if (request !== null) setReveal(null);
      return request;
    },
    sync(live: boolean) {
      const next = latestAfterPrompt();
      if (next === latest && (selected() === null || cardOf(selected()))) return;
      latest = next;
      setSelected(next);
      setReveal(live && next !== null ? { id: next, automatic: true } : null);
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
    /** Reveals the current card and owes it keyboard focus; false when there is none. */
    focus(): boolean {
      const shown = card();
      if (shown === undefined) return false;
      focusCard(shown);
      return true;
    },
    /** Whether card `id` is owed focus; taking it clears the debt. */
    takeFocus(id: string): boolean {
      if (focusOwed() !== id) return false;
      setFocusOwed(null);
      return true;
    },
    focusOwed,
  };
}
