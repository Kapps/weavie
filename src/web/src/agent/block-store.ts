import { type Accessor, createRoot, createSignal, type Setter, type Signal } from "solid-js";
import type { AgentBlockRecord, ClientSession } from "../bridge";
import { createSessionOwnedResource } from "../messaging/session-owned-state";
import { blockKey } from "./AgentPaneIdentity";
import type { ColumnFilter, TableSort } from "./agent-table-model";

/** How the user has arranged a table: its sort, and each column's filter by column name. */
export interface TableView {
  sort: Accessor<TableSort>;
  setSort: Setter<TableSort>;
  filters: Accessor<ReadonlyMap<string, ColumnFilter>>;
  setFilters: Setter<ReadonlyMap<string, ColumnFilter>>;
}

interface BlockSignals {
  blocks: Map<
    string,
    [Accessor<AgentBlockRecord | undefined>, Setter<AgentBlockRecord | undefined>]
  >;
  views: Map<string, TableView>;
  // What the user did to a finding's row: whether it is open, and the frame picked in its call path.
  rows: Map<string, unknown>;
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
      rows: new Map(),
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
  store.rows.clear();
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
    view = { sort, setSort, filters, setFilters };
    store.views.set(entryId, view);
  }
  return view;
}

// View state `key` of a transcript row, held for the session so a row scrolled away and back keeps it.
function rowState<T>(session: ClientSession, key: string, initial: T): Signal<T> {
  const rows = stores.get(session)?.rows;
  if (rows === undefined) return createSignal(initial);
  let state = rows.get(key) as Signal<T> | undefined;
  if (state === undefined) {
    state = createSignal(initial);
    rows.set(key, state);
  }
  return state;
}

/** Whether the finding at transcript row `entryId` is open. */
export const findingOpen = (session: ClientSession, entryId: string): Signal<boolean> =>
  rowState(session, entryId, false);

/** The frame picked in the call path of the finding at transcript row `entryId`; `initial` until the user picks one. */
export const pickedFrame = (
  session: ClientSession,
  entryId: string,
  initial: number,
): Signal<number> => rowState(session, `${entryId}:frame`, initial);

/** The latest state of the block `key` names, tracked reactively. */
export function agentBlock(session: ClientSession, key: string): AgentBlockRecord | undefined {
  const store = stores.get(session);
  return store === undefined ? undefined : signal(store, key)[0]();
}
