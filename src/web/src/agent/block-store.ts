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
  open: Map<string, Signal<boolean>>;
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

/** Whether the finding at transcript row `entryId` is open, held for the session so a row scrolled away and back keeps it. */
export function findingOpen(session: ClientSession, entryId: string): Signal<boolean> {
  const store = stores.get(session);
  if (store === undefined) return createSignal(false);
  let open = store.open.get(entryId);
  if (open === undefined) {
    open = createSignal(false);
    store.open.set(entryId, open);
  }
  return open;
}

/** The latest state of the block `key` names, tracked reactively. */
export function agentBlock(session: ClientSession, key: string): AgentBlockRecord | undefined {
  const store = stores.get(session);
  return store === undefined ? undefined : signal(store, key)[0]();
}
