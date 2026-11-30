import { type Accessor, createRoot, createSignal, type Setter, type Signal } from "solid-js";
import type { AgentBlockRecord, AgentDisplay, ClientSession } from "../bridge";
import { createSessionOwnedResource } from "../messaging/session-owned-state";
import { blockKey } from "./AgentPaneIdentity";
import { TableColumnWidths } from "./agent-table-columns";
import type { ColumnFilter, TableSort } from "./agent-table-model";

/** Presentation and record selections shared by every surface showing this transcript table. */
export interface TableView {
  columns: TableColumnWidths;
  layouts: { transcript: TableLayout; tab: TableLayout };
  mode: Signal<AgentDisplay["tableView"] | null>;
  expanded: Signal<number | null>;
  inspected: Signal<number | null>;
  sort: Accessor<TableSort>;
  setSort: Setter<TableSort>;
  filters: Accessor<ReadonlyMap<string, ColumnFilter>>;
  setFilters: Setter<ReadonlyMap<string, ColumnFilter>>;
}

/** Each surface has its own reading position and measured frame at its last unfiltered width. */
export interface TableLayout {
  anchor?: number;
  heights: Partial<
    Record<AgentDisplay["tableView"], { width: number; height: number; replacementCount: number }>
  >;
}

interface BlockSignals {
  blocks: Map<
    string,
    [Accessor<AgentBlockRecord | undefined>, Setter<AgentBlockRecord | undefined>]
  >;
  views: Map<string, TableView>;
  // What the user did to a finding's row: whether it is open, and the frame picked in its call path.
  open: Map<string, Signal<boolean>>;
  frames: Map<string, Signal<number>>;
  // The transcript generation the held blocks belong to; a newer one voids them all.
  generation: number;
  dispose: () => void;
}

// One signal per block, so a refreshing chart re-renders only itself.
const stores = createSessionOwnedResource<BlockSignals>(
  () =>
    createRoot((dispose) => ({
      blocks: new Map(),
      views: new Map(),
      open: new Map(),
      frames: new Map(),
      generation: -1,
      dispose,
    })),
  (_session, store) => store.dispose(),
);

function signal(store: BlockSignals, key: string) {
  let entry = store.blocks.get(key);
  if (entry === undefined) {
    entry = createRoot(() =>
      createSignal<AgentBlockRecord | undefined>(undefined, { equals: false }),
    );
    store.blocks.set(key, entry);
  }
  return entry;
}

/** Applies block records: a newer generation replaces every block, and an older record changes nothing. */
export function putBlocks(session: ClientSession, records: readonly AgentBlockRecord[]): void {
  const store = stores.get(session);
  if (store === undefined) return;
  for (const record of records) {
    if (record.generation < store.generation) continue;
    if (record.generation > store.generation) {
      clear(store);
      store.generation = record.generation;
    }
    const [read, write] = signal(
      store,
      blockKey(record.providerId, record.conversationId, record.block.id),
    );
    if ((read()?.revision ?? -1) < record.revision) write(record);
  }
}

/** Forgets every block when the transcript is replaced. */
export function clearBlocks(session: ClientSession): void {
  const store = stores.get(session);
  if (store === undefined) return;
  store.open.clear();
  store.frames.clear();
  store.views.clear();
  clear(store);
}

function clear(store: BlockSignals): void {
  for (const [, write] of store.blocks.values()) write(undefined);
}

/**
 * The view of the table on transcript row `entryId`, held for the session so a row the transcript unmounts when it
 * scrolls away comes back as the user left it. A block shown again is a new row, and so a new view.
 */
export function tableView(session: ClientSession, entryId: string): TableView | undefined {
  const store = stores.get(session);
  if (store === undefined) return undefined;
  let view = store.views.get(entryId);
  if (view === undefined) {
    const [sort, setSort] = createSignal<TableSort>(null);
    const [filters, setFilters] = createSignal<ReadonlyMap<string, ColumnFilter>>(new Map());
    view = {
      sort,
      setSort,
      filters,
      setFilters,
      columns: new TableColumnWidths(),
      layouts: { transcript: { heights: {} }, tab: { heights: {} } },
      mode: createSignal<AgentDisplay["tableView"] | null>(null),
      expanded: createSignal<number | null>(null),
      inspected: createSignal<number | null>(null),
    };
    store.views.set(entryId, view);
  }
  return view;
}

// View state of a transcript row, held for the session so a row scrolled away and back keeps it.
function rowState<T>(rows: Map<string, Signal<T>> | undefined, key: string, initial: T): Signal<T> {
  if (rows === undefined) return createSignal(initial);
  let state = rows.get(key);
  if (state === undefined) {
    state = createSignal(initial);
    rows.set(key, state);
  }
  return state;
}

/** Whether the finding at transcript row `entryId` is open. */
export const findingOpen = (session: ClientSession, entryId: string): Signal<boolean> =>
  rowState(stores.get(session)?.open, entryId, false);

/** The frame picked in call path `pathKey`, which names one pin of one row; `initial` until the user picks one. */
export const pickedFrame = (
  session: ClientSession,
  pathKey: string,
  initial: number,
): Signal<number> => rowState(stores.get(session)?.frames, pathKey, initial);

/** The latest state of the block `key` names, tracked reactively. */
export function agentBlock(session: ClientSession, key: string): AgentBlockRecord | undefined {
  const store = stores.get(session);
  return store === undefined ? undefined : signal(store, key)[0]();
}
